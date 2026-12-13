using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Services;
using PCHealth.Core;
using PCHealth.Core.Activity;
using PCHealth.Core.Formatting;
using PCHealth.Core.Rules;
using PCHealth.Core.Space;
using PCHealth.Platform.Space;

namespace PCHealth.App.ViewModels;

public sealed record SystemFileOptionViewModel(SystemFileOption Option, char? TargetDrive, IRelayCommand Command)
{
    public string Label => Option.Label;
    public string Effect => Option.Effect;
}

public sealed record SystemFileCardViewModel(string Severity, string Title, string Explanation, IReadOnlyList<SystemFileOptionViewModel> Options)
{
    public bool HasOptions => Options.Count > 0;
}

public sealed record RelocationViewModel(string Title, string Why, IReadOnlyList<string> Steps, string Path, string SizeText);

/// <summary>"Big system files & moving": hibernation file, pagefile, and folders worth moving off the Windows drive.</summary>
public sealed partial class SystemFilesViewModel : ObservableObject
{
    private readonly MonitorService _monitor;
    private readonly ActionService _actions;
    private readonly Func<string, string, bool> _confirm;
    private bool _relocationLoaded;

    public SystemFilesViewModel(MonitorService monitor, ActionService actions, Func<string, string, bool> confirm)
    {
        _monitor = monitor;
        _actions = actions;
        _confirm = confirm;
        _monitor.Updated += (_, _) => Apply();
        Apply();
    }

    public ObservableCollection<SystemFileCardViewModel> Cards { get; } = [];
    public ObservableCollection<string> Facts { get; } = [];
    public ObservableCollection<RelocationViewModel> Relocations { get; } = [];

    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private string? _statusDetail;
    [ObservableProperty] private string _statusKind = "Unknown";
    [ObservableProperty] private string _relocationText = "Looking for big folders on the Windows drive…";

    public async Task ActivateAsync()
    {
        if (_relocationLoaded) return;
        _relocationLoaded = true;
        await FindRelocationsAsync();
    }

    [RelayCommand]
    private async Task FindRelocationsAsync()
    {
        RelocationText = "Looking for big folders on the Windows drive…";
        Relocations.Clear();
        try
        {
            var candidates = await RelocationCandidates.FindAsync();
            var volumes = _monitor.State?.Volumes ?? [];
            var suggestions = RelocationAdvisor.Evaluate(candidates, volumes);
            foreach (var s in suggestions)
                Relocations.Add(new RelocationViewModel(s.Title, s.Why, s.Steps.Select((t, i) => $"{i + 1}. {t}").ToList(),
                    s.Candidate.Path, ByteSize.Format(s.Candidate.Bytes)));
            var boot = volumes.FirstOrDefault(v => v.IsBoot);
            RelocationText = suggestions.Count > 0
                ? "PC Health never moves your files. These are the steps to do it safely with Windows' or the app's own tools."
                : $"Nothing big enough to be worth moving was found on {boot?.Root ?? "the Windows drive"} (folders of 1 GB or more: Downloads, Videos, Pictures, Music, Documents, game libraries).";
        }
        catch (Exception ex)
        {
            RelocationText = "Couldn't look for folders: " + ex.Message;
        }
    }

    [RelayCommand]
    private void OpenFolder(string? path)
    {
        if (path is not null && Path.IsPathFullyQualified(path) && Directory.Exists(path))
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{path}\"") { UseShellExecute = false });
    }

    private void Apply()
    {
        if (_monitor.State is not { } state) return;
        var info = state.SystemFiles;
        Facts.Clear();
        Cards.Clear();
        if (info is null)
        {
            Facts.Add("Couldn't read hibernation and pagefile settings.");
            return;
        }

        Facts.Add(info.HibernationEnabled
            ? $"Hibernation: on · hiberfil.sys is {(info.HiberfilBytes is long h ? ByteSize.Format(h) : "an unknown size")} · Fast Startup {(info.FastStartupEnabled ? "on" : "off")}"
            : "Hibernation: off · hiberfil.sys isn't using any space");
        foreach (var p in info.Pagefiles)
            Facts.Add($"Pagefile: {p.Path} · {ByteSize.Format(p.AllocatedBytes)} reserved, {ByteSize.Format(p.CurrentUsageBytes)} in use (peak {ByteSize.Format(p.PeakUsageBytes)})");
        Facts.Add(info.AutomaticPagefile ? "Pagefile size: managed automatically by Windows" : "Pagefile size: set manually");
        Facts.Add($"Memory (RAM): {ByteSize.Format(info.TotalRamBytes)}");

        foreach (var a in state.SystemFileAdvice)
            Cards.Add(new SystemFileCardViewModel(a.Severity.ToString(), a.Title, a.Explanation,
                a.Options.Select(o => Option(o, a.TargetDrive)).ToList()));

        if (!info.HibernationEnabled)
        {
            Cards.Add(new SystemFileCardViewModel(nameof(Severity.Ok), "Hibernation is off",
                "The hibernation file isn't taking any space. Sleep still works. Turn it back on if you want Hibernate or Fast Startup again.",
                [Option(new SystemFileOption(SystemFileAction.HibernationFull, "Turn hibernation back on",
                    $"Windows recreates hiberfil.sys (about {ByteSize.Format(info.TotalRamBytes * 2 / 5)} on the Windows drive) and Fast Startup works again.", 0), null)]));
        }
    }

    private SystemFileOptionViewModel Option(SystemFileOption o, char? target) =>
        new(o, target, new AsyncRelayCommand(() => RunAsync(o, target), () => !Busy));

    private async Task RunAsync(SystemFileOption o, char? target)
    {
        if (Busy) return;
        string extra = o.Action switch
        {
            SystemFileAction.HibernationOff => "\n\nTo undo it later, use \"Turn hibernation back on\" on this screen.",
            SystemFileAction.MovePagefile => "\n\nYou'll need to restart for it to take effect. To undo it, use \"Put it back to Windows' default\" on this screen.",
            _ => "",
        };
        if (!_confirm(o.Label + "?",
                o.Effect + extra + "\n\nThis changes a Windows setting, so PC Health will create a System Restore point first. Continue?"))
            return;

        var request = o.Action switch
        {
            SystemFileAction.HibernationOff => new HelperRequest(HelperProtocol.SetHibernation, Option: "off", RestorePointFirst: true),
            SystemFileAction.HibernationReduced => new HelperRequest(HelperProtocol.SetHibernation, Option: "reduced", RestorePointFirst: true),
            SystemFileAction.HibernationFull => new HelperRequest(HelperProtocol.SetHibernation, Option: "full", RestorePointFirst: true),
            SystemFileAction.MovePagefile => new HelperRequest(HelperProtocol.MovePagefile, Volume: target, RestorePointFirst: true),
            SystemFileAction.ResetPagefile => new HelperRequest(HelperProtocol.ResetPagefile, RestorePointFirst: true),
            _ => throw new ArgumentOutOfRangeException(nameof(o)),
        };

        Busy = true;
        try
        {
            (StatusKind, StatusMessage, StatusDetail) = ("Unknown", o.Label + "…", null);
            var run = await _actions.RunAsync(request,
                "Changing hibernation or pagefile settings is a system change that needs administrator permission.",
                ActivityAreas.SystemFiles, o.Label, progress: new Progress<string>(t => StatusDetail = t));

            if (run.Ok)
            {
                var r = run.Result!;
                StatusKind = "Ok";
                StatusMessage = "Done: " + o.Label.ToLowerInvariant() + ".";
                StatusDetail = (r.BytesFreed is > 0 ? $"Freed {ByteSize.Format(r.BytesFreed.Value)}. " : "")
                    + (r.RestartNeeded ? "Restart your PC for this to take effect. " : "")
                    + (r.RestorePoint is { } rp ? rp.Message : "");
            }
            else
            {
                (StatusKind, StatusMessage, StatusDetail) = run.Outcome == ElevatedOutcome.Declined
                    ? ("Warning", "Not changed.", "Permission wasn't given.")
                    : ("Critical", "Not changed.", run.Message ?? run.Result?.Error ?? "Unknown error.");
            }
        }
        finally
        {
            Busy = false;
        }
        await _monitor.RefreshSystemFilesAsync();
    }
}
