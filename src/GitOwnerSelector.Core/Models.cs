using System.Collections.Generic;

namespace GitOwnerSelector.Core;


public sealed record Account(string Id, string Label, string Username, string Name, string Email)
{
	public override string ToString()
	{
		return Label + " · @" + Username;
	}
}


public sealed record FolderRule(string Id, string Folder, bool Recursive, string AccountId, string GitDirectory = "", bool? AutoSetupRemote = null);


public sealed class Settings
{
	public List<Account> Accounts { get; set; } = new List<Account>();

	public List<FolderRule> Rules { get; set; } = new List<FolderRule>();
}


public sealed record GitResult(int ExitCode, string Output, string Error);


public sealed record RepositoryReport(string Folder, string Status, string Account, string Summary, string NextStep, string PromptExplanation, string Details, string Level)
{
	public string Display => $"{Status}\n{Summary}\n\n사용할 인증 계정: {Account}\n계정 선택 창: {PromptExplanation}\n\n다음 할 일: {NextStep}";
}
