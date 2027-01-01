using System;
using MS43Logger.Core.Tuning;

namespace MS43Logger.AvaloniaApp;

/// <summary>
/// The knock marks on the ignition maps: one record of the drive and one remembered switch for the Tune tab, its map windows
/// and Live tuning. Off until it is switched on; the record fills either way, so the marks show what was already driven.
/// </summary>
public sealed class KnockMarks : ViewModelBase
{
    private readonly AppSettings _settings;

    public KnockMarks(AppSettings settings) => _settings = settings ?? throw new ArgumentNullException(nameof(settings));

    public KnockRecord Record { get; } = new();

    public bool IsOn
    {
        get => _settings.MarkKnock;
        set
        {
            if (_settings.MarkKnock == value)
            {
                return;
            }

            _settings.MarkKnock = value;
            _settings.Save();
            OnPropertyChanged();
        }
    }

    /// <summary>Forgets the knock seen so far, for every map.</summary>
    public void Clear()
    {
        Record.Clear();
        OnPropertyChanged(nameof(Record));
    }
}
