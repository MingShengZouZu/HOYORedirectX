using HOYORedirectX.Core.Games;

namespace HOYORedirectX.App.Services;

public interface IDialogService
{
    string? PickOpenFile(string title, string filter);
    string? PickSaveFile(string title, string filter, string defaultFileName);
    string? PickFolder(string title);
    bool ShowTargetEditor(TargetEntry entry, bool isNew);
    (CustomGameDefinition Game, string ExePath)? ShowAddCustomGame();
    string? PromptText(string title, string label, string initialValue);
    bool Confirm(string title, string message);
}
