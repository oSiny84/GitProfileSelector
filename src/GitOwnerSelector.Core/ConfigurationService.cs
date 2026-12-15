using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace GitOwnerSelector.Core;

public sealed class ConfigurationService
{
	private readonly Git git;

	private static readonly HashSet<string> ScanExcludedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		".git", ".test-work", ".pytest_cache", "__pycache__", ".mypy_cache", ".ruff_cache", ".venv", "venv", "node_modules", "bin",
		"obj", "dist", ".next", ".nuxt", ".vs", ".idea"
	};

	public string DataDirectory { get; }

	public string ManagedFile => Path.Combine(DataDirectory, "folders.gitconfig").Replace('\\', '/');

	private string SettingsFile => Path.Combine(DataDirectory, "settings.json");

	public ConfigurationService(Git git, string? dataDirectory = null)
	{
		this.git = git;
		DataDirectory = dataDirectory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GitOwnerSelector");
	}

	public Settings Load()
	{
		if (!File.Exists(SettingsFile))
		{
			return new Settings();
		}
		return JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)) ?? throw new InvalidOperationException("설정 파일을 읽을 수 없습니다.");
	}

	public static void ValidateAccount(Account account)
	{
		if (!Regex.IsMatch(account.Username, "^[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,37}[a-zA-Z0-9])?$"))
		{
			throw new InvalidOperationException("GitHub 아이디를 입력해 주세요. 이메일 주소가 아닌 @ 뒤의 아이디입니다.");
		}
		string[] array = new string[3] { account.Label, account.Name, account.Email };
		foreach (string text in array)
		{
			if (string.IsNullOrWhiteSpace(text) || text.Any(char.IsControl))
			{
				throw new InvalidOperationException("계정 별칭, 커밋 이름, 이메일을 모두 입력해 주세요.");
			}
		}
		if (!account.Email.Contains('@') || account.Email.Any(char.IsWhiteSpace))
		{
			throw new InvalidOperationException("올바른 커밋 이메일 주소를 입력해 주세요.");
		}
	}

	public async Task<FolderRule> CreateRule(string folder, bool recursive, string accountId, bool? autoSetupRemote = null)
	{
		folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.Trim()));
		if (!Directory.Exists(folder))
		{
			throw new InvalidOperationException("존재하는 폴더를 선택해 주세요.");
		}
		if (folder.IndexOfAny(new char[6] { '*', '?', '[', ']', '\n', '\r' }) >= 0)
		{
			throw new InvalidOperationException("경로에 [, ], *, ? 또는 줄바꿈이 있는 폴더는 지원하지 않습니다.");
		}
		string text = "";
		if (!recursive)
		{
			if (!SamePath(Git.Require(await git.Run("-C", folder, "rev-parse", "--show-toplevel")), folder))
			{
				throw new InvalidOperationException("해당 저장소만 적용하려면 저장소의 최상위 폴더를 선택해 주세요.");
			}
			text = Git.Require(await git.Run("-C", folder, "rev-parse", "--absolute-git-dir")).Replace('\\', '/');
			if (text.IndexOfAny(new char[4] { '*', '?', '[', ']' }) >= 0)
			{
				throw new InvalidOperationException("Git 경로에 지원하지 않는 패턴 문자가 있습니다.");
			}
		}
		return new FolderRule(Guid.NewGuid().ToString("N"), folder, recursive, accountId, text, autoSetupRemote);
	}

	public async Task<bool> IsEnabled()
	{
		GitResult gitResult = await git.Run("config", "--global", "--no-includes", "--fixed-value", "--get-all", "include.path", ManagedFile);
		int exitCode = gitResult.ExitCode;
		if ((uint)exitCode > 1u)
		{
			Git.Require(gitResult);
		}
		return gitResult.ExitCode == 0;
	}

	public async Task Save(Settings settings, bool enable = true)
	{
		foreach (Account account in settings.Accounts)
		{
			ValidateAccount(account);
		}
		if (settings.Rules.Any((FolderRule r) => settings.Accounts.All((Account a) => a.Id != r.AccountId)))
		{
			throw new InvalidOperationException("폴더 규칙에 연결된 계정을 찾을 수 없습니다.");
		}
		Directory.CreateDirectory(DataDirectory);
		StringBuilder stringBuilder = new StringBuilder("# Managed by GitOwnerSelector. Edit rules in the app.\n");
		Guid result = Guid.NewGuid();
		string path = result.ToString("N");
		string text = Path.Combine(DataDirectory, "profiles", path);
		Directory.CreateDirectory(text);
		foreach (Account account2 in settings.Accounts)
		{
			if (!Guid.TryParseExact(account2.Id, "N", out result))
			{
				throw new InvalidOperationException("잘못된 계정 ID입니다.");
			}
			string content = $"[user]\n\tname = {Quote(account2.Name)}\n\temail = {Quote(account2.Email)}\n[credential \"https://github.com\"]\n\tusername = {Quote(account2.Username)}\n\thelper =\n\thelper = manager\n";
			AtomicWrite(Path.Combine(text, account2.Id + ".gitconfig"), content);
		}
		foreach (FolderRule item in from r in settings.Rules
			orderby r.Folder.Length, (!r.Recursive) ? 1 : 0
			select r)
		{
			string text2 = (item.Recursive ? (item.Folder.Replace('\\', '/').TrimEnd('/') + "/") : item.GitDirectory);
			if (string.IsNullOrWhiteSpace(text2))
			{
				throw new InvalidOperationException("폴더 규칙의 Git 경로가 없습니다.");
			}
			string value = Path.Combine(text, item.AccountId + ".gitconfig").Replace('\\', '/');
			bool? autoSetupRemote = item.AutoSetupRemote;
			if (autoSetupRemote.HasValue)
			{
				bool valueOrDefault = autoSetupRemote == true;
				if (!Guid.TryParseExact(item.Id, "N", out result))
				{
					throw new InvalidOperationException("잘못된 폴더 규칙 ID입니다.");
				}
				string text3 = Path.Combine(text, "rule-" + item.Id + ".gitconfig").Replace('\\', '/');
				AtomicWrite(text3, $"[include]\n\tpath = {Quote(value)}\n[push]\n\tautoSetupRemote = {valueOrDefault.ToString().ToLowerInvariant()}\n");
				value = text3;
			}
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(22, 2, stringBuilder2);
			handler.AppendLiteral("[includeIf ");
			handler.AppendFormatted(Quote("gitdir/i:" + text2));
			handler.AppendLiteral("]\n\tpath = ");
			handler.AppendFormatted(Quote(value));
			handler.AppendLiteral("\n");
			stringBuilder2.Append(ref handler);
		}
		Backup(ManagedFile);
		Backup(SettingsFile);
		string? oldManaged = (File.Exists(ManagedFile) ? File.ReadAllText(ManagedFile) : null);
		string? oldSettings = (File.Exists(SettingsFile) ? File.ReadAllText(SettingsFile) : null);
		try
		{
			AtomicWrite(ManagedFile, stringBuilder.ToString());
			AtomicWrite(SettingsFile, JsonSerializer.Serialize(settings, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
			if (enable && settings.Rules.Count > 0)
			{
				bool enabled = await IsEnabled();
				if (!enabled || await IsOverriddenByGlobal())
				{
					Backup(GlobalTarget());
					// Re-adding moves the include after global user/credential values (Git drops the emptied section).
					if (enabled)
					{
						Git.Require(await git.Run("config", "--global", "--fixed-value", "--unset-all", "include.path", ManagedFile));
					}
					Git.Require(await git.Run("config", "--global", "--add", "include.path", ManagedFile));
					if (await IsOverriddenByGlobal())
					{
						throw new InvalidOperationException($"전역 Git 설정({GlobalTarget()})의 user/credential 값이 앱 include보다 뒤에 있어 폴더 규칙을 덮어씁니다.\n" +
							$"파일을 열어 'path = {ManagedFile}' 항목이 든 [include] 블록을 파일 맨 끝으로 옮겨 주세요.");
					}
				}
			}
		}
		catch
		{
			Restore(ManagedFile, oldManaged);
			Restore(SettingsFile, oldSettings);
			throw;
		}
	}

	// Git keeps the last value read, so global user/credential entries after the managed include override every folder rule.
	public async Task<bool> IsOverriddenByGlobal()
	{
		GitResult result = await git.Run("config", "--global", "--no-includes", "--null", "--list");
		if (result.ExitCode is not (0 or 1))
		{
			Git.Require(result);
		}
		bool afterManaged = false;
		bool overridden = false;
		foreach (string entry in result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
		{
			int split = entry.IndexOf('\n');
			string key = (split < 0) ? entry : entry.Substring(0, split);
			string value = (split < 0) ? "" : entry.Substring(split + 1);
			if (key.Equals("include.path", StringComparison.OrdinalIgnoreCase) && value == ManagedFile)
			{
				afterManaged = true;
				overridden = false;
			}
			else if (afterManaged && (key.StartsWith("user.", StringComparison.OrdinalIgnoreCase) || key.StartsWith("credential.", StringComparison.OrdinalIgnoreCase)))
			{
				overridden = true;
			}
		}
		return overridden;
	}

	public async Task Disable()
	{
		if (await IsEnabled())
		{
			Backup(GlobalTarget());
			Git.Require(await git.Run("config", "--global", "--fixed-value", "--unset-all", "include.path", ManagedFile));
		}
	}

	private async Task<string> InspectTechnical(string folder)
	{
		Git.Require(await git.Run("-C", folder, "rev-parse", "--git-dir"));
		List<string> lines = new List<string>
		{
			"검사 폴더: " + folder,
			""
		};
		string[] array = new string[4] { "user.name", "user.email", "push.autoSetupRemote", "push.default" };
		int exitCode;
		foreach (string key in array)
		{
			GitResult gitResult = await git.Run("-C", folder, "config", "--show-origin", "--get", key);
			exitCode = gitResult.ExitCode;
			if ((uint)exitCode > 1u)
			{
				Git.Require(gitResult);
			}
			lines.Add(key + ": " + ((gitResult.ExitCode == 0) ? gitResult.Output : "미설정"));
		}
		GitResult gitResult2 = await git.Run("-C", folder, "config", "--get-urlmatch", "credential.username", "https://github.com");
		exitCode = gitResult2.ExitCode;
		if ((uint)exitCode > 1u)
		{
			Git.Require(gitResult2);
		}
		lines.Add("GitHub 기본 인증 계정: " + ((gitResult2.ExitCode == 0) ? gitResult2.Output : "미설정"));
		lines.Add("인증 도우미: " + (await git.Run("-C", folder, "config", "--get-urlmatch", "credential.helper", "https://github.com")).Output.Trim());
		if ((await git.Run("-C", folder, "config", "--local", "--get-regexp", "^(user\\.|credential\\.|url\\.|push\\.)")).ExitCode == 0)
		{
			lines.Add("\n주의: 저장소 자체에 사용자/인증/URL/push 설정이 있습니다. 폴더의 기본값보다 우선할 수 있습니다.");
		}
		lines.Add("자동 브랜치 연결은 첫 기본 push 때 적용됩니다. remote 등록이 필요하며 push.default가 simple, current, upstream일 때 동작합니다.");
		string text = Git.Require(await git.Run("-C", folder, "remote"));
		array = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
		foreach (string key in array)
		{
			string text2 = Git.Require(await git.Run("-C", folder, "remote", "get-url", "--push", "--all", key.Trim()));
			string[] array2 = text2.Split('\n', StringSplitOptions.RemoveEmptyEntries);
			foreach (string text3 in array2)
			{
				if (!Uri.TryCreate(text3, UriKind.Absolute, out Uri? uri) || uri.Scheme != "https" || uri.Host != "github.com")
				{
					lines.Add("\n" + key + ": HTTPS github.com 주소가 아닙니다. 이 앱의 인증 계정 지정이 적용되지 않습니다.");
				}
				else
				{
					lines.Add("\n" + key + ": https://github.com" + uri.AbsolutePath);
					GitResult gitResult3 = await git.Run("-C", folder, "config", "--get-urlmatch", "credential.username", text3);
					lines.Add("  주소별 기본 계정: " + ((gitResult3.ExitCode == 0) ? gitResult3.Output : "미설정"));
					if (uri.UserInfo.Length > 0)
					{
						lines.Add("  주의: remote URL에 인증 정보가 있어 폴더 기본 계정보다 우선합니다.");
					}
				}
			}
		}
		lines.Add("\n이 검사는 로컬 설정을 확인합니다. 실제 GitHub 접근 권한은 ‘접근 테스트’로 확인하세요.");
		return string.Join("\n", lines);
	}

	public async Task<string> TestAccess(string folder)
	{
		string text = Git.Require(await git.Run("-C", folder, "remote", "get-url", "--push", "origin"));
		if (!Uri.TryCreate(text, UriKind.Absolute, out Uri? result) || result.Scheme != "https" || result.Host != "github.com" || result.UserInfo.Length != 0)
		{
			throw new InvalidOperationException("접근 테스트는 사용자 정보가 없는 https://github.com/... origin 주소에서 지원합니다.");
		}
		if ((await git.RunWithTimeout(TimeSpan.FromSeconds(45L), "-C", folder, "-c", "credential.interactive=false", "-c", "core.askPass=", "ls-remote", text, "HEAD")).ExitCode != 0)
		{
			throw new InvalidOperationException("원격 읽기 실패. 계정 로그인, 저장소 권한, 네트워크를 확인해 주세요.");
		}
		return "원격 읽기 성공. 공개 저장소는 로그인 없이도 성공할 수 있으며, 쓰기 권한이나 실제 push 계정까지 증명하지는 않습니다.";
	}

	private string GlobalTarget()
	{
		string? text = git.EnvironmentValue("GIT_CONFIG_GLOBAL");
		if (!string.IsNullOrEmpty(text))
		{
			return text;
		}
		string path = git.EnvironmentValue("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		string text2 = Path.Combine(path, ".gitconfig");
		string text3 = Path.Combine(git.EnvironmentValue("XDG_CONFIG_HOME") ?? Path.Combine(path, ".config"), "git", "config");
		if (!File.Exists(text2) && File.Exists(text3))
		{
			return text3;
		}
		return text2;
	}

	private void Backup(string file)
	{
		if (File.Exists(file))
		{
			string text = Path.Combine(DataDirectory, "backups");
			Directory.CreateDirectory(text);
			string destFileName = Path.Combine(text, DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-" + Path.GetFileName(file));
			File.Copy(file, destFileName);
		}
	}

	private static string Quote(string value)
	{
		return "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n")
			.Replace("\t", "\\t") + "\"";
	}

	private static bool SamePath(string left, string right)
	{
		return string.Equals(Path.GetFullPath(left).TrimEnd(new char[2] { '\\', '/' }), Path.GetFullPath(right).TrimEnd(new char[2] { '\\', '/' }), StringComparison.OrdinalIgnoreCase);
	}

	private static void AtomicWrite(string path, string content)
	{
		string text = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
		try
		{
			File.WriteAllText(text, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
			File.Move(text, path, overwrite: true);
		}
		finally
		{
			if (File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}

	private static void Restore(string path, string? content)
	{
		if (content == null)
		{
			File.Delete(path);
		}
		else
		{
			AtomicWrite(path, content);
		}
	}

	public async Task<string> Inspect(string folder)
	{
		RepositoryReport repositoryReport = await Diagnose(folder);
		return repositoryReport.Display + "\n\n── 자세한 Git 설정 ──\n" + repositoryReport.Details;
	}

	public async Task<RepositoryReport> Diagnose(string folder, CancellationToken cancellationToken = default(CancellationToken))
	{
		cancellationToken.ThrowIfCancellationRequested();
		string gitDirectory = Git.Require(await git.Run("-C", folder, "rev-parse", "--absolute-git-dir"));
		Settings saved = Load();
		bool enabled = await IsEnabled();
		FolderRule? rule = (from r in saved.Rules
			orderby r.Folder.Length, (!r.Recursive) ? 1 : 0
			select r).LastOrDefault((FolderRule r) => (!r.Recursive) ? SamePath(gitDirectory, r.GitDirectory) : IsInside(gitDirectory, r.Folder));
		Account? expected = ((enabled && rule != null) ? saved.Accounts.Find((Account a) => a.Id == rule.AccountId) : null);
		string name = await Config(new string[2] { "--get", "user.name" });
		string email = await Config(new string[2] { "--get", "user.email" });
		string hostAccount = await Config(new string[3] { "--get-urlmatch", "credential.username", "https://github.com" });
		List<string> notes = new List<string>();
		HashSet<string> accounts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		bool unsupported = false;
		bool missing = false;
		bool conflict = false;
		bool helperUnknown = false;
		string text = Git.Require(await git.Run("-C", folder, "remote"));
		bool hasRemote = !string.IsNullOrWhiteSpace(text);
		string[] array = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
		string remote;
		for (int num = 0; num < array.Length; num++)
		{
			remote = array[num];
			cancellationToken.ThrowIfCancellationRequested();
			string text2 = Git.Require(await git.Run("-C", folder, "remote", "get-url", "--push", "--all", remote.Trim()));
			string[] array2 = text2.Split('\n', StringSplitOptions.RemoveEmptyEntries);
			foreach (string url in array2)
			{
				if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || uri.Scheme != "https" || uri.Host != "github.com")
				{
					unsupported = true;
					notes.Add(remote + ": GitHub HTTPS 주소가 아닙니다. SSH 등의 인증은 이 앱이 설정하지 않습니다.");
					continue;
				}
				string username = await Config(new string[3] { "--get-urlmatch", "credential.username", url });
				if (uri.UserInfo.Length > 0)
				{
					conflict = true;
					notes.Add(remote + ": 주소 자체에 인증 정보가 들어 있어 폴더의 계정보다 우선할 수 있습니다.");
					continue;
				}
				if (string.IsNullOrWhiteSpace(username))
				{
					missing = true;
				}
				else
				{
					accounts.Add(username);
				}
				List<string> list = (await Config(new string[3] { "--get-urlmatch", "credential.helper", url })).Split('\n').ToList();
				int num3 = list.FindLastIndex(string.IsNullOrWhiteSpace);
				if (num3 >= 0)
				{
					list = list.Skip(num3 + 1).ToList();
				}
				bool flag = list.Count != 1;
				if (!flag)
				{
					string text3 = list[0].Trim();
					bool flag2 = ((text3 == "manager" || text3 == "manager-core") ? true : false);
					flag = !flag2;
				}
				if (flag)
				{
					helperUnknown = true;
				}
				if (expected != null && !string.Equals(username, expected.Username, StringComparison.OrdinalIgnoreCase))
				{
					conflict = true;
				}
				notes.Add(remote + ": " + (string.IsNullOrWhiteSpace(username) ? "인증 계정 지정 없음" : ("@" + username)));
			}
		}
		if (expected != null && (name != expected.Name || !string.Equals(email, expected.Email, StringComparison.OrdinalIgnoreCase)))
		{
			conflict = true;
			notes.Add("커밋 작성자 또는 이메일이 앱에서 선택한 프로필과 다릅니다. 저장소 자체 설정 등이 우선 적용될 수 있습니다.");
		}
		if (expected != null && await IsOverriddenByGlobal())
		{
			conflict = true;
			notes.Add("전역 Git 설정의 user/credential 값이 앱 설정보다 뒤에 있어 폴더 규칙을 덮어씁니다. ‘연결된 폴더’에서 폴더를 선택하고 ‘선택한 설정 수정’ → ‘폴더에 계정 적용’을 누르면 순서가 정리됩니다.");
		}
		if (!enabled && rule != null)
		{
			notes.Add("앱에 폴더 규칙은 저장되어 있지만 ‘앱 설정 전체 해제’ 상태라 현재 Git에는 연결되지 않습니다.");
		}
		if (expected != null)
		{
			notes.Add($"앱 규칙: {rule!.Folder} → {expected}");
		}
		else
		{
			notes.Add("이 저장소에 활성화된 앱 규칙은 없습니다. 기존 Git 설정을 기준으로 검사했습니다.");
		}
		string displayAccount;
		if (accounts.Count > 0)
		{
			displayAccount = string.Join(", ", accounts.Select((string a) => "@" + a));
		}
		else
		{
			displayAccount = ((!hasRemote && hostAccount.Length > 0) ? ("@" + hostAccount + " (기본값만 확인)") : "지정 없음 / 판별 불가");
		}
		string status;
		string summary;
		string next;
		string prompt;
		string level;
		if (!hasRemote)
		{
			status = "원격 저장소 없음";
			summary = "아직 코드를 보낼 주소가 등록되지 않았습니다. 계정 설정만으로 push할 수 없습니다.";
			next = "GitHub 저장소를 만든 뒤 remote 주소를 등록하고 다시 검사하세요.";
			prompt = "보낼 주소가 없어 아직 판단할 수 없습니다.";
			level = "warning";
		}
		else if (unsupported)
		{
			status = "지원 밖 주소 포함";
			summary = "SSH 또는 GitHub.com HTTPS 이외의 주소가 있습니다. 이것만으로 Git 설정이 잘못됐다는 뜻은 아닙니다.";
			next = "이 앱으로 인증 계정을 지정하려면 해당 remote를 GitHub HTTPS 주소로 사용하세요. SSH를 유지한다면 SSH 키를 따로 확인하세요.";
			prompt = "SSH 키나 다른 서버의 인증 방식에 따라 달라집니다.";
			level = "warning";
		}
		else if (conflict)
		{
			status = "확인 필요 · 설정 충돌";
			summary = "선택한 프로필과 실제 설정이 다르거나, remote 주소에 별도 인증 정보가 있습니다.";
			next = "아래 자세한 설정에서 저장소 자체 설정과 remote 주소를 확인한 뒤 원하는 계정으로 맞춰 주세요.";
			prompt = "다른 계정이 사용되거나 선택 창이 뜰 수 있어 현재 상태로 확정할 수 없습니다.";
			level = "warning";
		}
		else if (missing)
		{
			status = "계정 지정 없음";
			summary = "push에 사용할 GitHub 계정이 하나로 지정되어 있지 않습니다. 커밋 이름·이메일 설정과는 별개입니다.";
			next = "‘이 저장소 설정하기’ 또는 계정·폴더 설정에서 계정을 연결하고 적용하세요.";
			prompt = "여러 계정이 저장되어 있으면 선택 창이 뜰 수 있습니다. 저장된 인증 정보에 따라 바로 진행되거나 로그인 창이 뜰 수도 있습니다.";
			level = "missing";
		}
		else if (helperUnknown || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(email))
		{
			status = "확인 필요";
			summary = "인증 계정은 지정되어 있지만 커밋 정보가 비어 있거나 인증 도우미 구성을 확인해야 합니다.";
			next = "커밋 이름·이메일을 등록하고 Git Credential Manager 로그인 상태를 확인하세요.";
			prompt = "다른 인증 도우미 설정 또는 로그인 상태에 따라 달라집니다.";
			level = "warning";
		}
		else
		{
			string text3 = ((expected == null) ? "기존 Git 설정 사용" : "설정 적용됨");
			level = "ok";
			prompt = "계정 선택을 줄이는 설정은 확인됐습니다. 실제 인증이나 선택 창 표시 여부를 보장하는 검사는 아닙니다.";
			next = "해당 계정으로 로그인되어 있으면 사용하시면 됩니다. 최초 로그인·인증 만료·조직 SSO 시 재인증이 필요할 수 있습니다.";
			summary = "확인한 GitHub HTTPS 주소의 인증 계정과 커밋 작성자 정보가 지정되어 있습니다.";
			status = text3;
		}
		remote = string.Join("\n", notes);
		string details = remote + "\n\n" + await InspectTechnical(folder);
		return new RepositoryReport(folder, status, displayAccount, summary, next, prompt, details, level);
		async Task<string> Config(string[] args)
		{
			cancellationToken.ThrowIfCancellationRequested();
			GitResult gitResult = await git.Run(new string[3] { "-C", folder, "config" }.Concat(args).ToArray());
			if (gitResult.ExitCode == 1)
			{
				return "";
			}
			return Git.Require(gitResult);
		}
	}

	private static bool IsInside(string path, string parent)
	{
		return Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
	}

	public async Task Scan(string root, IProgress<RepositoryReport> results, IProgress<string> progress, CancellationToken cancellationToken, bool includeNestedRepositories = false)
	{
		root = Path.GetFullPath(root);
		if (!Directory.Exists(root))
		{
			throw new InvalidOperationException("존재하는 폴더를 선택하세요.");
		}
		await Task.Run(async () =>
		{
			Stack<string> pending = new Stack<string>();
			pending.Push(root);
			int visited = 0;
			string? folder;
			while (pending.TryPop(out folder))
			{
				cancellationToken.ThrowIfCancellationRequested();
				int num = visited + 1;
				visited = num;
				if (num > 20000)
				{
					throw new InvalidOperationException("20,000개 폴더까지 점검했습니다. 범위를 좁혀 다시 검사하세요. 현재 결과는 일부입니다.");
				}
				if (visited % 25 == 1)
				{
					progress.Report($"폴더 탐색 중 · {visited}개 확인");
				}
				try
				{
					string path = Path.Combine(folder, ".git");
					if (!Directory.Exists(path) && !File.Exists(path))
					{
						goto IL_01f0;
					}
					progress.Report("저장소 검사 중 · " + folder);
					try
					{
						IProgress<RepositoryReport> progress2 = results;
						progress2.Report(await Diagnose(folder, cancellationToken));
					}
					catch (OperationCanceledException)
					{
						throw;
					}
					catch (Exception)
					{
						results.Report(new RepositoryReport(folder, "검사 실패", "확인 불가", "Git 설정을 읽지 못했습니다. 폴더 권한이나 Git 설정 파일을 확인하세요.", "이 저장소를 개별 검사해 주세요.", "판단할 수 없습니다.", "저장소 손상, 접근 권한 또는 Git 설정 오류일 수 있습니다.", "error"));
					}
					if (includeNestedRepositories)
					{
						goto IL_01f0;
					}
					continue;
					IL_01f0:
					foreach (string item in Directory.EnumerateDirectories(folder))
					{
						if (!ScanExcludedFolders.Contains(Path.GetFileName(item)))
						{
							if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
							{
								results.Report(new RepositoryReport(item, "검사 제외 · 연결 폴더", "확인 불가", "심볼릭 링크나 정션은 중복·순환 탐색을 막기 위해 건너뛰었습니다.", "필요하면 실제 대상 폴더를 직접 선택해 검사하세요.", "판단할 수 없습니다.", "하위 저장소를 검사하지 않았습니다.", "error"));
							}
							else
							{
								pending.Push(item);
							}
						}
					}
				}
				catch (Exception ex3) when ((ex3 is UnauthorizedAccessException || ex3 is IOException) ? true : false)
				{
					results.Report(new RepositoryReport(folder, "폴더 접근 실패", "확인 불가", "이 폴더의 하위 항목을 읽지 못해 일부 저장소가 누락될 수 있습니다.", "폴더 접근 권한을 확인하세요.", "판단할 수 없습니다.", "접근하지 못한 경로: " + folder, "error"));
				}
			}
		}, cancellationToken);
	}
}
