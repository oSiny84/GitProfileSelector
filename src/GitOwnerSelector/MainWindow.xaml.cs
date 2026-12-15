using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using GitOwnerSelector.Core;
using Microsoft.Win32;

namespace GitOwnerSelector;

public partial class MainWindow : Window
{
	private sealed record RuleRow(string Id, string Folder, string Account, string Scope, string AutoPush);

	private readonly Git git = new Git();

	private readonly ConfigurationService service;

	private Settings settings = new Settings();

	private bool busy;

	private readonly ObservableCollection<RepositoryReport> scanRows = new ObservableCollection<RepositoryReport>();

	private CancellationTokenSource? scanCancellation;

	public MainWindow()
	{
		InitializeComponent();
		service = new ConfigurationService(git);
		ScanResults.ItemsSource = scanRows;
		Closed += (object? _, EventArgs _) =>
		{
			scanCancellation?.Cancel();
		};
		if (Enumerable.Contains(Environment.GetCommandLineArgs(), "--render-preview"))
		{
			Status.Text = "화면 미리보기 · Git 설정 변경 없음";
			return;
		}
		Loaded += async (object _, RoutedEventArgs _) =>
		{
			await Work(async () =>
			{
				string version = Git.Require(await git.Run("--version"));
				Git.Require(await git.Run("credential-manager", "--version"));
				settings = service.Load();
				Refresh();
				if (settings.Rules.Count > 0)
				{
					Workspace.SelectedIndex = 1;
				}
				Output.Text = version + "\nGit Credential Manager 사용 가능\n\n계정 프로필과 폴더를 연결하면 설정이 적용됩니다. 로그인은 계정별로 한 번씩 진행하세요.";
			}, showResult: false);
		};
	}

	private async Task Work(Func<Task> action, bool showResult = true)
	{
		if (busy)
		{
			return;
		}
		busy = true;
		Workspace.IsEnabled = false;
		DisableButton.IsEnabled = false;
		Status.Text = "작업 중…";
		if (showResult)
		{
			ResultPanel.IsExpanded = true;
		}
		try
		{
			await action();
			TextBlock status = Status;
			status.Text = ((await service.IsEnabled()) ? "● 폴더별 계정 설정 활성화" : "○ 폴더별 계정 설정 비활성화");
		}
		catch (Exception ex)
		{
			Status.Text = "작업을 완료하지 못했습니다";
			Output.Text = ex.Message;
			ResultPanel.IsExpanded = true;
			MessageBox.Show(this, ex.Message, "확인해 주세요", MessageBoxButton.OK, MessageBoxImage.Exclamation);
			try
			{
				settings = service.Load();
				Refresh();
			}
			catch
			{
			}
		}
		finally
		{
			busy = false;
			Workspace.IsEnabled = true;
			DisableButton.IsEnabled = true;
		}
	}

	private void Refresh(string? accountId = null)
	{
		if (accountId == null)
		{
			accountId = (Profiles.SelectedItem as Account)?.Id;
		}
		Profiles.ItemsSource = null;
		Profiles.ItemsSource = settings.Accounts;
		RuleAccount.ItemsSource = null;
		RuleAccount.ItemsSource = settings.Accounts;
		Account? selectedItem = settings.Accounts.Find((Account a) => a.Id == accountId) ?? settings.Accounts.FirstOrDefault();
		Profiles.SelectedItem = selectedItem;
		RuleAccount.SelectedItem = selectedItem;
		Rules.ItemsSource = settings.Rules.Select((FolderRule r) =>
		{
			string id = r.Id;
			string folder = r.Folder;
			string account = settings.Accounts.Find((Account a) => a.Id == r.AccountId)?.ToString() ?? "?";
			string scope = (r.Recursive ? "하위 포함" : "이 저장소");
			bool? autoSetupRemote = r.AutoSetupRemote;
			string autoPush = ((!autoSetupRemote.HasValue) ? "기존 설정" : ((autoSetupRemote != true) ? "끄기" : "켜기"));
			return new RuleRow(id, folder, account, scope, autoPush);
		}).ToList();
		RuleCount.Text = $"연결된 폴더 · {settings.Rules.Count}개";
		EmptyRules.Visibility = ((settings.Rules.Count != 0) ? Visibility.Collapsed : Visibility.Visible);
	}

	private void ProfileSelected(object sender, SelectionChangedEventArgs e)
	{
		if (Profiles.SelectedItem is Account account)
		{
			ProfileLabel.Text = account.Label;
			Username.Text = account.Username;
			CommitName.Text = account.Name;
			CommitEmail.Text = account.Email;
			RuleAccount.SelectedItem = account;
		}
	}

	private void NewProfile(object sender, RoutedEventArgs e)
	{
		Profiles.SelectedItem = null;
		ProfileLabel.Clear();
		Username.Clear();
		CommitName.Clear();
		CommitEmail.Clear();
		ProfileLabel.Focus();
	}

	private async void SaveProfile(object sender, RoutedEventArgs e)
	{
		await Work(async () =>
		{
			Account account = new Account((Profiles.SelectedItem as Account)?.Id ?? Guid.NewGuid().ToString("N"), ProfileLabel.Text.Trim(), Username.Text.Trim(), CommitName.Text.Trim(), CommitEmail.Text.Trim());
			ConfigurationService.ValidateAccount(account);
			settings.Accounts.RemoveAll((Account a) => a.Id == account.Id);
			settings.Accounts.Add(account);
			await service.Save(settings, enable: false);
			Refresh(account.Id);
			Output.Text = "프로필을 저장했습니다. ‘GitHub 로그인’으로 이 계정의 인증을 등록하세요.";
		});
	}

	private async void DeleteProfile(object sender, RoutedEventArgs e)
	{
		await Work(async () =>
		{
			Account a = (Profiles.SelectedItem as Account) ?? throw new InvalidOperationException("삭제할 계정을 선택해 주세요.");
			if (settings.Rules.Any((FolderRule r) => r.AccountId == a.Id))
			{
				throw new InvalidOperationException("먼저 이 계정과 연결된 폴더를 해제해 주세요.");
			}
			settings.Accounts.Remove(a);
			await service.Save(settings, enable: false);
			Refresh();
			if (settings.Accounts.Count == 0)
			{
				NewProfile(sender, e);
			}
			Output.Text = "프로필을 삭제했습니다. GitHub 로그인 정보는 Credential Manager에 유지됩니다.";
		});
	}

	private async void Login(object sender, RoutedEventArgs e)
	{
		await Work(async () =>
		{
			Account a = (Profiles.SelectedItem as Account) ?? throw new InvalidOperationException("계정 프로필을 먼저 저장하고 선택해 주세요.");
			Output.Text = "@" + a.Username + " 계정으로 브라우저에서 로그인해 주세요. 최대 5분간 기다립니다.";
			Git.Require(await git.RunWithTimeout(TimeSpan.FromMinutes(5L), "credential-manager", "github", "login", "--username", a.Username, "--browser"));
			Output.Text = "@" + a.Username + " 로그인 절차가 완료되었습니다. ‘로그인된 계정 확인’으로 등록 상태를 확인할 수 있습니다.";
		});
	}

	private async void ListAccounts(object sender, RoutedEventArgs e)
	{
		await Work(async () =>
		{
			string text = Git.Require(await git.Run("credential-manager", "github", "list"));
			Output.Text = (string.IsNullOrWhiteSpace(text) ? "등록된 GitHub 인증 계정이 없습니다." : ("Git Credential Manager에 등록된 계정\n\n" + text));
		});
	}

	private void Browse(object sender, RoutedEventArgs e)
	{
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = "계정을 연결할 폴더 선택"
		};
		if (openFolderDialog.ShowDialog(this) == true)
		{
			Folder.Text = openFolderDialog.FolderName;
		}
	}

	private async void ApplyRule(object sender, RoutedEventArgs e)
	{
		await Work(async () =>
		{
			Account account = (RuleAccount.SelectedItem as Account) ?? throw new InvalidOperationException("연결할 계정을 선택해 주세요.");
			bool? autoSetupRemote = AutoPush.SelectedIndex switch
			{
				1 => (bool?)true, 
				2 => false, 
				_ => null, 
			};
			FolderRule rule = await service.CreateRule(Folder.Text, Recursive.IsChecked == true, account.Id, autoSetupRemote);
			settings.Rules.RemoveAll((FolderRule r) => string.Equals(r.Folder, rule.Folder, StringComparison.OrdinalIgnoreCase) && r.Recursive == rule.Recursive);
			settings.Rules.Add(rule);
			await service.Save(settings);
			Refresh(account.Id);
			Workspace.SelectedIndex = 1;
			Rules.SelectedItem = Rules.Items.Cast<RuleRow>().First((RuleRow r) => r.Id == rule.Id);
			ResultPanel.IsExpanded = true;
			Output.Text = rule.Folder + "\n→ @" + account.Username + " 적용 완료\n\n앱을 종료해도 설정이 유지됩니다. 더 구체적인 하위 폴더 규칙이 우선합니다.\n‘설정 검사’로 저장소별 설정과 SSH 주소 여부를 확인하세요.";
		});
	}

	private void RuleSelected(object sender, SelectionChangedEventArgs e)
	{
		LoadSelectedRule();
	}

	private void LoadSelectedRule()
	{
		object? selectedItem = Rules.SelectedItem;
		RuleRow? row = selectedItem as RuleRow;
		if (row != null)
		{
			FolderRule rule = settings.Rules.First((FolderRule r) => r.Id == row.Id);
			Folder.Text = rule.Folder;
			Recursive.IsChecked = rule.Recursive;
			ComboBox autoPush = AutoPush;
			bool? autoSetupRemote = rule.AutoSetupRemote;
			int selectedIndex = (autoSetupRemote.HasValue ? ((autoSetupRemote == true) ? 1 : 2) : 0);
			autoPush.SelectedIndex = selectedIndex;
			RuleAccount.SelectedItem = settings.Accounts.Find((Account a) => a.Id == rule.AccountId);
		}
	}

	private void EditRule(object sender, RoutedEventArgs e)
	{
		if (Rules.SelectedItem is RuleRow)
		{
			LoadSelectedRule();
			Workspace.SelectedIndex = 0;
			ResultPanel.IsExpanded = false;
		}
	}

	private void AddFolder(object sender, RoutedEventArgs e)
	{
		Rules.SelectedItem = null;
		Folder.Clear();
		Recursive.IsChecked = true;
		AutoPush.SelectedIndex = 0;
		Workspace.SelectedIndex = 0;
		ResultPanel.IsExpanded = false;
		Folder.Focus();
	}

	internal void ShowFolderPreview()
	{
		settings = new Settings();
		settings.Accounts.Add(new Account("preview-work", "회사", "example-work", "Example", "work@example.com"));
		settings.Accounts.Add(new Account("preview-personal", "개인", "example-personal", "Example", "personal@example.com"));
		string[] array = new string[6] { "backend", "dashboard", "mobile-app", "shared-components", "deployment", "documentation" };
		foreach (string text in array)
		{
			settings.Rules.Add(new FolderRule(text, "D:\\Projects\\work\\" + text, Recursive: true, "preview-work", "", true));
		}
		settings.Rules.Add(new FolderRule("personal", "D:\\Projects\\personal", Recursive: true, "preview-personal"));
		Refresh();
		Workspace.SelectedIndex = 1;
		Rules.SelectedIndex = 0;
		Status.Text = "미리보기 예시 데이터 · 실제 계정 / 폴더 아님";
	}

	internal void ShowScanPreview()
	{
		ScanRoot.Text = "D:\\Projects";
		scanRows.Add(new RepositoryReport("D:\\Projects\\work\\backend", "설정 적용됨", "@example-work", "선택한 계정의 설정이 적용되어 있습니다.", "해당 계정으로 로그인되어 있으면 사용하시면 됩니다.", "최초 로그인 또는 인증 만료 시에는 다시 로그인해야 할 수 있습니다.", "미리보기 예시", "ok"));
		scanRows.Add(new RepositoryReport("D:\\Projects\\personal\\blog", "계정 지정 없음", "지정 없음", "push에 사용할 GitHub 계정이 하나로 지정되어 있지 않습니다. 커밋 이름·이메일 설정과는 별개입니다.", "아래 ‘이 저장소 설정하기’에서 계정을 선택하고 적용하세요.", "여러 계정이 저장되어 있으면 선택 창이 뜰 수 있습니다. 저장된 인증 정보에 따라 바로 진행되거나 로그인 창이 뜰 수도 있습니다.", "미리보기 예시", "missing"));
		scanRows.Add(new RepositoryReport("D:\\Projects\\work\\legacy", "확인 필요 · 설정 충돌", "@example-personal", "폴더에서 선택한 계정과 실제 Git 설정이 다릅니다.", "저장소 자체 설정을 확인하세요.", "다른 계정이 사용될 수 있습니다.", "미리보기 예시", "warning"));
		scanRows.Add(new RepositoryReport("D:\\Projects\\personal\\ssh-project", "지원 밖 주소 포함", "확인 불가", "SSH 주소는 이 앱의 인증 설정 대상이 아닙니다.", "SSH 키 설정을 확인하세요.", "SSH 인증 방식에 따라 달라집니다.", "미리보기 예시", "warning"));
		ScanSummary.Text = "예시 결과 · 설정 확인 1 · 계정 없음 1 · 확인 필요 2";
		ScanResults.SelectedIndex = 1;
		Workspace.SelectedIndex = 2;
		Status.Text = "미리보기 예시 데이터 · 실제 검사 결과 아님";
	}

	private async void RemoveRule(object sender, RoutedEventArgs e)
	{
		await Work(async () =>
		{
			RuleRow row = (Rules.SelectedItem as RuleRow) ?? throw new InvalidOperationException("연결을 해제할 폴더를 목록에서 선택해 주세요.");
			settings.Rules.RemoveAll((FolderRule r) => r.Id == row.Id);
			await service.Save(settings);
			Refresh();
			Output.Text = "폴더 연결을 해제했습니다. 기존 Git 설정 또는 상위 폴더 규칙이 다시 적용됩니다.";
		});
	}

	private async Task<string?> InspectionFolder()
	{
		string? targetFolder = ((Workspace.SelectedIndex != 1) ? Folder.Text : (Rules.SelectedItem as RuleRow)?.Folder);
		if (!string.IsNullOrWhiteSpace(targetFolder) && (await git.Run("-C", targetFolder, "rev-parse", "--git-dir")).ExitCode == 0)
		{
			return targetFolder;
		}
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = "검사할 실제 Git 저장소를 선택하세요"
		};
		return (openFolderDialog.ShowDialog(this) == true) ? openFolderDialog.FolderName : null;
	}

	private async void Inspect(object sender, RoutedEventArgs e)
	{
		await Work(async () =>
		{
			string? folder = await InspectionFolder();
			if (folder != null)
			{
				RepositoryReport item = await service.Diagnose(folder);
				scanRows.Clear();
				scanRows.Add(item);
				ScanRoot.Text = folder;
				ScanSummary.Text = "선택한 저장소 1개 검사 완료 · 하위 저장소는 아래 검사 버튼으로 확인하세요.";
				ScanResults.SelectedIndex = 0;
				Workspace.SelectedIndex = 2;
				ResultPanel.IsExpanded = false;
			}
		});
	}

	private async void TestAccess(object sender, RoutedEventArgs e)
	{
		await Work(async () =>
		{
			string? text = await InspectionFolder();
			if (text != null)
			{
				TextBox output = Output;
				output.Text = await service.TestAccess(text);
				ResultPanel.IsExpanded = true;
			}
		});
	}

	private async void Disable(object sender, RoutedEventArgs e)
	{
		await Work(async () =>
		{
			await service.Disable();
			Output.Text = "앱이 추가한 전역 include 연결을 제거했습니다. 기존 Git 설정이 다시 사용됩니다.\n프로필과 폴더 목록은 보관됩니다. 다시 적용하려면 폴더에 계정 적용을 누르세요.";
		});
	}

	private void OpenData(object sender, RoutedEventArgs e)
	{
		Directory.CreateDirectory(service.DataDirectory);
		Process.Start(new ProcessStartInfo("explorer.exe")
		{
			ArgumentList = { service.DataDirectory },
			UseShellExecute = false
		});
	}

	private void PickScanFolder(object sender, RoutedEventArgs e)
	{
		OpenFolderDialog openFolderDialog = new OpenFolderDialog
		{
			Title = "하위 Git 저장소를 점검할 폴더 선택"
		};
		if (openFolderDialog.ShowDialog(this) == true)
		{
			ScanRoot.Text = openFolderDialog.FolderName;
		}
	}

	private async void ScanFolders(object sender, RoutedEventArgs e)
	{
		if (busy)
		{
			return;
		}
		if (string.IsNullOrWhiteSpace(ScanRoot.Text))
		{
			ScanSummary.Text = "검사할 폴더를 먼저 선택해 주세요.";
			return;
		}
		busy = true;
		using CancellationTokenSource cancellation = new CancellationTokenSource();
		scanCancellation = cancellation;
		bool valueOrDefault = ScanNested.IsChecked == true;
		TabItem setupTab = SetupTab;
		TabItem foldersTab = FoldersTab;
		Button disableButton = DisableButton;
		Button startScan = StartScan;
		Button pickScan = PickScan;
		TextBox scanRoot = ScanRoot;
		bool flag = (ScanNested.IsEnabled = false);
		bool flag3 = (scanRoot.IsEnabled = flag);
		bool flag5 = (pickScan.IsEnabled = flag3);
		bool flag7 = (startScan.IsEnabled = flag5);
		bool flag9 = (disableButton.IsEnabled = flag7);
		bool isEnabled = (foldersTab.IsEnabled = flag9);
		setupTab.IsEnabled = isEnabled;
		StopScan.IsEnabled = true;
		ResultPanel.IsExpanded = false;
		scanRows.Clear();
		DiagnosisTitle.Text = "저장소를 찾고 있습니다…";
		DiagnosisBody.Text = "";
		DiagnosisDetails.Clear();
		Progress<RepositoryReport> results = new Progress<RepositoryReport>((RepositoryReport report) =>
		{
			scanRows.Add(report);
			if (scanRows.Count == 1)
			{
				ScanResults.SelectedIndex = 0;
			}
		});
		Progress<string> progress = new Progress<string>((string message) =>
		{
			ScanSummary.Text = message;
		});
		string outcome = "검사 완료";
		try
		{
			await service.Scan(ScanRoot.Text, results, progress, cancellation.Token, valueOrDefault);
		}
		catch (OperationCanceledException)
		{
			outcome = "중지됨 · 아래는 검사한 일부 결과";
		}
		catch (Exception ex2)
		{
			outcome = "검사 미완료 · " + ex2.Message;
		}
		finally
		{
			await ((DispatcherObject)this).Dispatcher.InvokeAsync((Action)(() =>
			{
			}), (DispatcherPriority)4);
			ScanSummary.Text = $"{outcome}\n설정 확인 {Enumerable.Count(scanRows, (RepositoryReport r) => r.Level == "ok")} · 계정 없음 {Enumerable.Count(scanRows, (RepositoryReport r) => r.Level == "missing")} · 확인 필요 {Enumerable.Count(scanRows, (RepositoryReport r) => r.Level == "warning")} · 실패/제외 {Enumerable.Count(scanRows, (RepositoryReport r) => r.Level == "error")}";
			if (scanRows.Count == 0)
			{
				DiagnosisTitle.Text = "표시할 저장소가 없습니다.";
				DiagnosisBody.Text = "검사 범위에서 .git 폴더 또는 파일이 있는 작업 저장소를 찾지 못했습니다. bare 저장소는 점검 대상이 아닙니다.";
			}
			TabItem setupTab2 = SetupTab;
			TabItem foldersTab2 = FoldersTab;
			Button disableButton2 = DisableButton;
			Button startScan2 = StartScan;
			Button pickScan2 = PickScan;
			TextBox scanRoot2 = ScanRoot;
			flag = (ScanNested.IsEnabled = true);
			flag3 = (scanRoot2.IsEnabled = flag);
			flag5 = (pickScan2.IsEnabled = flag3);
			flag7 = (startScan2.IsEnabled = flag5);
			flag9 = (disableButton2.IsEnabled = flag7);
			isEnabled = (foldersTab2.IsEnabled = flag9);
			setupTab2.IsEnabled = isEnabled;
			StopScan.IsEnabled = false;
			scanCancellation = null;
			busy = false;
		}
	}

	private void CancelScan(object sender, RoutedEventArgs e)
	{
		scanCancellation?.Cancel();
		ScanSummary.Text = "중지 요청 중 · 현재 Git 명령이 끝나면 멈춥니다.";
	}

	private void ScanResultSelected(object sender, SelectionChangedEventArgs e)
	{
		if (ScanResults.SelectedItem is RepositoryReport repositoryReport)
		{
			DiagnosisTitle.Text = repositoryReport.Status;
			TextBlock diagnosisTitle = DiagnosisTitle;
			string level = repositoryReport.Level;
			Color color;
			if (level == "ok")
			{
				color = Color.FromRgb(24, 115, 70);
			}
			else
			{
				color = ((!(level == "error")) ? Colors.DarkOrange : Colors.Firebrick);
			}
			diagnosisTitle.Foreground = new SolidColorBrush(color);
			DiagnosisBody.Text = $"{repositoryReport.Summary}\n사용할 인증 계정: {repositoryReport.Account}\n계정 선택 창: {repositoryReport.PromptExplanation}\n다음 할 일: {repositoryReport.NextStep}";
			DiagnosisDetails.Text = repositoryReport.Details;
		}
	}

	private void ConfigureScanned(object sender, RoutedEventArgs e)
	{
		if (!busy && ScanResults.SelectedItem is RepositoryReport repositoryReport)
		{
			Folder.Text = repositoryReport.Folder;
			Recursive.IsChecked = false;
			AutoPush.SelectedIndex = 0;
			Workspace.SelectedIndex = 0;
			ResultPanel.IsExpanded = false;
		}
	}
}
