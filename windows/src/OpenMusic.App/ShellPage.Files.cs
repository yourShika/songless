using OpenMusic.App.Services;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace OpenMusic.App;

/// <summary>Saved files that couldn't be read at launch (<see cref="AppServices.FileProblems"/>): one warning above the
/// page says which, the name the damaged file was kept under and what Songless used instead, with Show Files to open its
/// folder. It shows once; a problem found later (the queue, the downloads) opens it again. iOS: the "Couldn't Read Saved
/// Data" alert (RootView).</summary>
public sealed partial class ShellPage
{
    private InfoBar? _fileProblemBar;
    private int _fileProblemsShown;

    private void InitFileProblemBar()
    {
        App.Services.FileProblemsChanged += ShowFileProblems;
        ShowFileProblems();
    }

    private void ShowFileProblems()
    {
        var problems = App.Services.FileProblems;
        if (problems.Count == _fileProblemsShown) return;
        _fileProblemsShown = problems.Count;
        if (_fileProblemBar is null)
        {
            var show = new Button { Content = Strings.T("Show Files") };
            AutomationProperties.SetAutomationId(show, "FileProblemShowFiles");
            show.Click += async (_, _) =>
            {
                var copy = App.Services.FileProblems.Select(p => p.Problem.BrokenCopy).OfType<string>().FirstOrDefault();
                var folder = copy is not null ? Path.GetDirectoryName(copy)! : AppServices.DataDirectory;
                try
                {
                    await Windows.System.Launcher.LaunchFolderPathAsync(folder);
                }
                catch (Exception e)
                {
                    Log.Error("open the data folder", e);
                }
            };
            _fileProblemBar = new InfoBar
            {
                Title = Strings.T("Couldn't Read Saved Data"),
                Severity = InfoBarSeverity.Warning,
                IsClosable = true,
                ActionButton = show,
            };
            AutomationProperties.SetAutomationId(_fileProblemBar, "FileProblemBar");
            InfoBars.Children.Insert(0, _fileProblemBar);
            _fileProblemBar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (_, _) => UpdateInfoBars());
        }
        _fileProblemBar.Message = string.Join("\n", problems.Select(Describe));
        _fileProblemBar.IsOpen = true;
    }

    /// <summary>One line per file: what is in it, what happened, and the name the damaged file was kept under.</summary>
    internal static string Describe(AppServices.FileProblem problem)
    {
        var label = Strings.T(problem.Label);
        var copy = problem.Problem.BrokenCopy is { } path ? Path.GetFileName(path) : "";
        return problem.Problem switch
        {
            { WasMissing: true } => Strings.F("{0}: the file was missing. Songless went back to the last good copy.", label),
            { BrokenCopy: null } => Strings.F("{0}: the file couldn't be read. Songless leaves it as it is and won't save changes to it until the next start.", label),
            { PartlyRead: true } => Strings.F("{0}: some entries couldn't be read and were left out. The full file was kept as {1}.", label, copy),
            { FromBackup: true } => Strings.F("{0}: the file was damaged. Songless kept it as {1} and went back to the last good copy.", label, copy),
            _ => Strings.F("{0}: the file was damaged. Songless kept it as {1} and started over.", label, copy),
        };
    }
}
