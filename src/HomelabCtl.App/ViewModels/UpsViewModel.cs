using System.Globalization;
using HomelabCtl.App.Services;
using UpsTools.Core;

namespace HomelabCtl.App.ViewModels;

/// <summary>A UPS of the UPS Tools mesh as its widgets show it: grid, charge, load, time left, and who it is read through.</summary>
public sealed class UpsViewModel(string key, string title) : ObservableObject
{
    /// <summary>Below this much output, the UPS counts as idle: its estimate of time left means nothing.</summary>
    private const double IdleW = 5;

    public string Key { get; } = key;

    public string Title { get; private set => Set(ref field, value); } = title;
    public string StateText { get; private set => Set(ref field, value); } = "Not heard";
    public Tone StateTone { get; private set => Set(ref field, value); } = Tone.Neutral;
    public bool HasReading { get; private set => Set(ref field, value); }
    public double BatteryPercent { get; private set => Set(ref field, value); }
    public string BatteryText { get; private set => Set(ref field, value); } = "—";
    public Tone BatteryTone { get; private set => Set(ref field, value); }

    /// <summary>"120 W"; "—" without a reading.</summary>
    public string LoadText { get; private set => Set(ref field, value); } = "—";

    /// <summary>"About 6 h 10 m left" on battery; "Charging 40 W" on the grid; else empty.</summary>
    public string LoadDetail { get; private set => Set(ref field, value); } = "";

    /// <summary>"Read through DESKTOP-ABC at 12:40"; or why it isn't read.</summary>
    public string Source { get; private set => Set(ref field, value); } = "The UPS Tools mesh hasn't mentioned it yet";

    /// <summary>The mesh doesn't mention it (any more): its widget keeps the title it was added with.</summary>
    public void NotHeard()
    {
        (StateText, StateTone, HasReading) = ("Not heard", Tone.Neutral, false);
        Source = "The UPS Tools mesh doesn't mention it now";
    }

    public void Update(UpsReading reading)
    {
        Title = reading.Title;
        var status = reading.Status;
        var current = status is not null && reading.Error is null;
        HasReading = status is not null;
        (StateText, StateTone) = (status?.GridPresent, current) switch
        {
            (_, false) => ("Unreachable", Tone.Neutral),
            (true, _) => ("On grid", Tone.Good),
            (false, _) => ("On battery", Tone.Warning),
            _ => ("Online", Tone.Good),
        };

        if (status?.BatteryPercent is { } percent)
        {
            BatteryPercent = percent;
            BatteryText = $"{percent} %";
            BatteryTone = status.GridPresent == false ? (percent <= 20 ? Tone.Bad : Tone.Warning) : Tone.Good;
        }
        else
        {
            (BatteryPercent, BatteryText, BatteryTone) = (0, "—", Tone.Neutral);
        }

        LoadText = status?.TotalOutputW is { } load ? UpsFormat.Watts(load) : "—";
        LoadDetail = status?.GridPresent == false && status.EstimatedRuntime is { } runtime && (status.RuntimeLoadW ?? 0) >= IdleW
            ? $"About {UpsFormat.Duration(runtime)} left"
            : status?.GridPresent == true && status.BatteryFlowW is > IdleW and var charging ? $"Charging {UpsFormat.Watts(charging)}" : "";

        var at = reading.ReadAt is { } read ? $" at {read.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}" : "";
        Source = reading.Error is { } error
            ? reading.Holder is { } through ? $"Through {through}: {error}" : error
            : $"Read through {reading.Holder}{at}";
    }
}
