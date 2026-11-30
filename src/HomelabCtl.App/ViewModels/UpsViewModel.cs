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

    /// <summary>The grid's voltage, "231 V" (what it draws, "160 W", if the UPS doesn't tell the voltage); "Off" on battery; "—" without a reading.</summary>
    public string GridText { get; private set => Set(ref field, value); } = "—";

    /// <summary>Good on the grid; a warning off it, or with the voltage more than 10 % off what it should be.</summary>
    public Tone GridTone { get; private set => Set(ref field, value); }

    /// <summary>"Drawing 160 W", "Low voltage · drawing 160 W"; "On battery" off the grid; else empty.</summary>
    public string GridDetail { get; private set => Set(ref field, value); } = "";

    /// <summary>"Read through DESKTOP-ABC at 12:40"; or why it isn't read.</summary>
    public string Source { get; private set => Set(ref field, value); } = "The UPS Tools mesh hasn't mentioned it yet";

    /// <summary>
    /// The grid as the UPS sees it: off (on battery); its voltage, low or high when more than 10 % off 230 V (or
    /// 120 V, where the grid is that), and what is drawn from it; or, from a UPS that doesn't tell the voltage, only
    /// what is drawn.
    /// </summary>
    private static (string Text, Tone Tone, string Detail) Grid(UpsStatus? status)
    {
        if (status?.GridPresent == false) return ("Off", Tone.Warning, "On battery");
        if (status?.AcInputVoltage is { } volts and > 0)
        {
            var nominal = volts >= 160 ? 230 : 120;
            var off = volts < nominal * 0.9 ? "Low voltage" : volts > nominal * 1.1 ? "High voltage" : null;
            var detail = (off, status.AcInputW) switch
            {
                (null, { } watts) => $"Drawing {UpsFormat.Watts(watts)}",
                ({ } word, { } watts) => $"{word} · drawing {UpsFormat.Watts(watts)}",
                _ => off ?? "",
            };
            return ($"{volts:0} V", off is null ? Tone.Good : Tone.Warning, detail);
        }
        return status?.AcInputW is { } drawn ? (UpsFormat.Watts(drawn), Tone.Good, "Drawn from the grid") : ("—", Tone.Neutral, "");
    }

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

        (GridText, GridTone, GridDetail) = Grid(status);

        var at = reading.ReadAt is { } read ? $" at {read.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)}" : "";
        Source = reading.Error is { } error
            ? reading.Holder is { } through ? $"Through {through}: {error}" : error
            : $"Read through {reading.Holder}{at}";
    }
}
