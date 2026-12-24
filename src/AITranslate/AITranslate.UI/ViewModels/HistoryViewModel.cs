using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using AITranslate.Core.History;
using AITranslate.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public sealed class HistoryItemViewModel
{
    public HistoryItemViewModel(HistoryRecord record)
    {
        Record = record ?? throw new ArgumentNullException(nameof(record));
        PreviewResult = ExtractPreview(record.ResultsJson);
        LanguagePairLabel = $"{FormatCode(record.SourceLang)} → {FormatCode(record.TargetLang)}";
        FormattedTime = record.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public HistoryRecord Record { get; }

    public long Id => Record.Id;

    public string SourceText => Record.SourceText;

    public string SourceLang => Record.SourceLang;

    public string TargetLang => Record.TargetLang;

    public string SceneId => Record.SceneId;

    public string PreviewResult { get; }

    public string LanguagePairLabel { get; }

    public string FormattedTime { get; }

    private static string FormatCode(string? code) =>
        string.IsNullOrWhiteSpace(code) ? "AUTO" : code.ToUpperInvariant();

    private static string ExtractPreview(string? resultsJson)
    {
        if (string.IsNullOrWhiteSpace(resultsJson))
        {
            return string.Empty;
        }

        try
        {
            using var doc = JsonDocument.Parse(resultsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in doc.RootElement.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    foreach (var preferredName in new[] { "ContentText", "Text", "Translation", "Content" })
                    {
                        foreach (var prop in element.EnumerateObject())
                        {
                            if (prop.Name.Equals(preferredName, StringComparison.OrdinalIgnoreCase)
                                && prop.Value.ValueKind == JsonValueKind.String)
                            {
                                var text = prop.Value.GetString();
                                if (!string.IsNullOrWhiteSpace(text))
                                {
                                    return text.Trim();
                                }
                            }
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Fallback to raw snippet below.
        }

        return resultsJson.Length > 140 ? $"{resultsJson[..140]}..." : resultsJson;
    }
}

public sealed partial class HistoryViewModel : ObservableObject
{
    private readonly IHistoryStore _historyStore;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly Action<HistoryRecord>? _onRestore;
    private readonly LocalizationService? _localization;

    public HistoryViewModel(
        IHistoryStore historyStore,
        IUiDispatcher uiDispatcher,
        Action<HistoryRecord>? onRestore = null,
        LocalizationService? localization = null)
    {
        _historyStore = historyStore ?? throw new ArgumentNullException(nameof(historyStore));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));
        _onRestore = onRestore;
        _localization = localization;
        Records = new ObservableCollection<HistoryItemViewModel>();
    }

    public ObservableCollection<HistoryItemViewModel> Records { get; }

    [ObservableProperty]
    private string _searchKeyword = string.Empty;

    [ObservableProperty]
    private HistoryItemViewModel? _selectedRecord;

    [ObservableProperty]
    private bool _isLoading;

    public int RecordCount => Records.Count;

    public string RecordCountText
    {
        get
        {
            if (_localization is null)
            {
                return RecordCount.ToString(CultureInfo.InvariantCulture);
            }

            var template = _localization.GetString("History.RecordCount");
            return template.Contains("{0}", StringComparison.Ordinal)
                ? string.Format(CultureInfo.CurrentCulture, template, RecordCount)
                : $"{RecordCount}";
        }
    }

    public bool HasRecords => Records.Count > 0;

    public event EventHandler<HistoryRecord>? RecordRestoreRequested;

    [RelayCommand]
    private async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        _uiDispatcher.Post(() => IsLoading = true);
        try
        {
            var keyword = string.IsNullOrWhiteSpace(SearchKeyword) ? null : SearchKeyword.Trim();
            var items = await _historyStore
                .SearchAsync(keyword, limit: 100, offset: 0, cancellationToken)
                .ConfigureAwait(false);

            _uiDispatcher.Post(() =>
            {
                Records.Clear();
                foreach (var record in items)
                {
                    Records.Add(new HistoryItemViewModel(record));
                }

                SelectedRecord = Records.FirstOrDefault();
                OnPropertyChanged(nameof(RecordCount));
                OnPropertyChanged(nameof(RecordCountText));
                OnPropertyChanged(nameof(HasRecords));
            });
        }
        finally
        {
            _uiDispatcher.Post(() => IsLoading = false);
        }
    }

    [RelayCommand]
    private Task SearchAsync(CancellationToken cancellationToken = default) =>
        LoadAsync(cancellationToken);

    [RelayCommand]
    private void RestoreRecord(HistoryItemViewModel? item)
    {
        var target = item ?? SelectedRecord;
        if (target is null)
        {
            return;
        }

        _onRestore?.Invoke(target.Record);
        RecordRestoreRequested?.Invoke(this, target.Record);
    }

    [RelayCommand]
    private async Task DeleteRecordAsync(HistoryItemViewModel? item, CancellationToken cancellationToken = default)
    {
        if (item is null)
        {
            return;
        }

        var deleted = await _historyStore.DeleteAsync(item.Id, cancellationToken).ConfigureAwait(false);
        if (!deleted)
        {
            return;
        }

        _uiDispatcher.Post(() =>
        {
            Records.Remove(item);
            if (ReferenceEquals(SelectedRecord, item))
            {
                SelectedRecord = Records.FirstOrDefault();
            }

            OnPropertyChanged(nameof(RecordCount));
            OnPropertyChanged(nameof(RecordCountText));
            OnPropertyChanged(nameof(HasRecords));
        });
    }

    [RelayCommand]
    private async Task ClearAllAsync(CancellationToken cancellationToken = default)
    {
        await _historyStore.ClearAsync(cancellationToken).ConfigureAwait(false);

        _uiDispatcher.Post(() =>
        {
            Records.Clear();
            SelectedRecord = null;
            OnPropertyChanged(nameof(RecordCount));
            OnPropertyChanged(nameof(RecordCountText));
            OnPropertyChanged(nameof(HasRecords));
        });
    }
}
