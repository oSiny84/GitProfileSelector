using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace GitOwnerSelector.Core;

public sealed class Git(IReadOnlyDictionary<string, string?>? environment = null)
{
	public string? EnvironmentValue(string key)
	{
		if (environment == null || !environment.TryGetValue(key, out string? value))
		{
			return Environment.GetEnvironmentVariable(key);
		}
		return value;
	}

	public async Task<GitResult> Run(params string[] args)
	{
		return await RunWithTimeout(TimeSpan.FromSeconds(20L), args);
	}

	public async Task<GitResult> RunWithTimeout(TimeSpan timeout, params string[] args)
	{
		ProcessStartInfo processStartInfo = new ProcessStartInfo("git")
		{
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8
		};
		foreach (string item in args)
		{
			processStartInfo.ArgumentList.Add(item);
		}
		processStartInfo.Environment["GIT_TERMINAL_PROMPT"] = "0";
		if (environment != null)
		{
			foreach (var (key, value) in environment)
			{
				processStartInfo.Environment[key] = value;
			}
		}
		using Process process = Process.Start(processStartInfo) ?? throw new InvalidOperationException("Git을 실행할 수 없습니다.");
		Task<string> output = process.StandardOutput.ReadToEndAsync();
		Task<string> error = process.StandardError.ReadToEndAsync();
		using CancellationTokenSource cancel = new CancellationTokenSource(timeout);
		try
		{
			await process.WaitForExitAsync(cancel.Token);
		}
		catch (OperationCanceledException)
		{
			process.Kill(entireProcessTree: true);
			await process.WaitForExitAsync();
			throw new InvalidOperationException("Git 작업 시간이 초과되었습니다. 로그인 상태나 네트워크를 확인해 주세요.");
		}
		int exitCode = process.ExitCode;
		string output2 = (await output).TrimEnd();
		return new GitResult(exitCode, output2, (await error).TrimEnd());
	}

	public static string Require(GitResult result)
	{
		if (result.ExitCode != 0)
		{
			throw new InvalidOperationException((result.Error.Length > 0) ? result.Error : "Git 명령을 실행하지 못했습니다.");
		}
		return result.Output;
	}
}
