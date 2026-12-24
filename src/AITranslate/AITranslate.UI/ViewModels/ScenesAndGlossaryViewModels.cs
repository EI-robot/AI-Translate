using System.Collections.ObjectModel;
using AITranslate.Core.Models;
using AITranslate.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public sealed partial class SceneItemViewModel : ObservableObject
{
    public SceneItemViewModel(ScenePrompt model)
    {
        ArgumentNullException.ThrowIfNull(model);

        Id = string.IsNullOrWhiteSpace(model.Id) ? $"custom-{Guid.NewGuid():N}" : model.Id;
        _name = model.Name;
        _description = model.Description;
        IsBuiltIn = model.IsBuiltIn;
        _isDefault = model.IsDefault;

        var systemMsg = model.Messages.FirstOrDefault(m =>
            string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase));
        _systemPrompt = systemMsg?.Content ?? string.Empty;
    }

    public string Id { get; }

    public bool IsBuiltIn { get; }

    public bool CanDelete => !IsBuiltIn;

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _description = string.Empty;

    [ObservableProperty]
    private bool _isDefault;

    [ObservableProperty]
    private string _systemPrompt = string.Empty;

    public ScenePrompt ToModel() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        Description = Description.Trim(),
        IsBuiltIn = IsBuiltIn,
        IsDefault = IsDefault,
        Messages =
        [
            new ChatMessageItem("system", SystemPrompt),
            new ChatMessageItem("user", "$content")
        ]
    };
}

public sealed partial class ScenesSettingsViewModel : ObservableObject
{
    private readonly AppStateService _appState;
    private readonly IUiDispatcher _uiDispatcher;

    public ScenesSettingsViewModel(AppStateService appState, IUiDispatcher uiDispatcher)
    {
        _appState = appState ?? throw new ArgumentNullException(nameof(appState));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));

        Scenes = new ObservableCollection<SceneItemViewModel>();
        LoadFromConfig();
    }

    public ObservableCollection<SceneItemViewModel> Scenes { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedScene))]
    private SceneItemViewModel? _selectedScene;

    public bool HasSelectedScene => SelectedScene is not null;

    [RelayCommand]
    private async Task AddSceneAsync(CancellationToken cancellationToken = default)
    {
        var nextScenes = Scenes.Select(s => s.ToModel()).ToList();
        var model = new ScenePrompt
        {
            Id = $"custom-{Guid.NewGuid():N}",
            Name = "Custom Scene",
            Description = "Custom translation prompt",
            IsBuiltIn = false,
            IsDefault = nextScenes.Count == 0,
            Messages =
            [
                new ChatMessageItem(
                    "system",
                    "You are a professional translator. Translate the user's text from $source to $target accurately. Output only the translation."),
                new ChatMessageItem("user", "$content")
            ]
        };

        nextScenes.Add(model);
        var item = new SceneItemViewModel(model);
        _uiDispatcher.Post(() =>
        {
            Scenes.Add(item);
            SelectedScene = item;
        });

        await PersistScenesAsync(nextScenes, cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SaveSceneAsync(CancellationToken cancellationToken = default)
    {
        var nextScenes = Scenes.Select(s => s.ToModel()).ToList();
        if (nextScenes.Count > 0 && !nextScenes.Any(s => s.IsDefault))
        {
            nextScenes[0].IsDefault = true;
            _uiDispatcher.Post(() =>
            {
                if (Scenes.Count > 0 && !Scenes.Any(s => s.IsDefault))
                {
                    Scenes[0].IsDefault = true;
                }
            });
        }

        await PersistScenesAsync(nextScenes, cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task DeleteSceneAsync(SceneItemViewModel? scene, CancellationToken cancellationToken = default)
    {
        if (scene is null || scene.IsBuiltIn)
        {
            return;
        }

        var index = Scenes.IndexOf(scene);
        if (index < 0)
        {
            return;
        }

        var nextScenes = Scenes
            .Where(s => !ReferenceEquals(s, scene))
            .Select(s => s.ToModel())
            .ToList();
        if (nextScenes.Count > 0 && !nextScenes.Any(s => s.IsDefault))
        {
            nextScenes[0].IsDefault = true;
        }

        _uiDispatcher.Post(() =>
        {
            var currentIndex = Scenes.IndexOf(scene);
            if (currentIndex >= 0)
            {
                Scenes.RemoveAt(currentIndex);
            }

            if (scene.IsDefault && Scenes.Count > 0)
            {
                Scenes[0].IsDefault = true;
            }

            if (ReferenceEquals(SelectedScene, scene))
            {
                var fallbackIndex = currentIndex >= 0 ? currentIndex : index;
                SelectedScene = Scenes.Count > 0
                    ? Scenes[Math.Min(fallbackIndex, Scenes.Count - 1)]
                    : null;
            }
        });

        await PersistScenesAsync(nextScenes, cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SetDefaultSceneAsync(SceneItemViewModel? scene, CancellationToken cancellationToken = default)
    {
        if (scene is null)
        {
            return;
        }

        var nextScenes = Scenes.Select(s =>
        {
            var model = s.ToModel();
            model.IsDefault = ReferenceEquals(s, scene);
            return model;
        }).ToList();

        _uiDispatcher.Post(() =>
        {
            foreach (var item in Scenes)
            {
                item.IsDefault = ReferenceEquals(item, scene);
            }
        });

        await PersistScenesAsync(nextScenes, cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task ResetDefaultsAsync(CancellationToken cancellationToken = default)
    {
        var defaults = AppStateService.CreateDefaultScenes();
        var customScenes = Scenes.Where(s => !s.IsBuiltIn).Select(s => s.ToModel()).ToList();
        foreach (var custom in customScenes)
        {
            custom.IsDefault = false;
        }

        var nextScenes = defaults.Concat(customScenes).ToList();

        _uiDispatcher.Post(() =>
        {
            Scenes.Clear();
            foreach (var builtIn in defaults)
            {
                Scenes.Add(new SceneItemViewModel(builtIn));
            }

            foreach (var custom in customScenes)
            {
                Scenes.Add(new SceneItemViewModel(custom));
            }

            SelectedScene = Scenes.FirstOrDefault();
        });

        await PersistScenesAsync(nextScenes, cancellationToken).ConfigureAwait(false);
    }

    private void LoadFromConfig()
    {
        var source = _appState.Config.Scenes.Count > 0
            ? _appState.Config.Scenes
            : AppStateService.CreateDefaultScenes();

        Scenes.Clear();
        foreach (var scene in source)
        {
            Scenes.Add(new SceneItemViewModel(scene));
        }

        if (Scenes.Count > 0 && !Scenes.Any(s => s.IsDefault))
        {
            Scenes[0].IsDefault = true;
        }

        SelectedScene = Scenes.FirstOrDefault();
    }

    private async Task PersistScenesAsync(List<ScenePrompt> scenes, CancellationToken cancellationToken)
    {
        if (scenes.Count > 0 && !scenes.Any(s => s.IsDefault))
        {
            scenes[0].IsDefault = true;
        }

        _appState.Config.Scenes = scenes;
        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }
}

public sealed partial class GlossarySettingsViewModel : ObservableObject
{
    private readonly AppStateService _appState;
    private readonly IUiDispatcher _uiDispatcher;

    public GlossarySettingsViewModel(AppStateService appState, IUiDispatcher uiDispatcher)
    {
        _appState = appState ?? throw new ArgumentNullException(nameof(appState));
        _uiDispatcher = uiDispatcher ?? throw new ArgumentNullException(nameof(uiDispatcher));

        Entries = new ObservableCollection<GlossaryEntry>();
        foreach (var entry in _appState.Config.Glossary)
        {
            Entries.Add(new GlossaryEntry
            {
                SourceTerm = entry.SourceTerm,
                TargetTerm = entry.TargetTerm,
                SourceLanguage = entry.SourceLanguage,
                TargetLanguage = entry.TargetLanguage,
                Note = entry.Note,
                IsEnabled = entry.IsEnabled
            });
        }
    }

    public ObservableCollection<GlossaryEntry> Entries { get; }

    public bool HasEntries => Entries.Count > 0;

    [ObservableProperty]
    private string _newSourceTerm = string.Empty;

    [ObservableProperty]
    private string _newTargetTerm = string.Empty;

    [ObservableProperty]
    private string _newNote = string.Empty;

    [RelayCommand]
    private async Task AddEntryAsync(CancellationToken cancellationToken = default)
    {
        var source = NewSourceTerm?.Trim() ?? string.Empty;
        var target = NewTargetTerm?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
        {
            return;
        }

        var note = string.IsNullOrWhiteSpace(NewNote) ? null : NewNote.Trim();
        var entry = new GlossaryEntry
        {
            SourceTerm = source,
            TargetTerm = target,
            Note = note,
            IsEnabled = true
        };

        var nextEntries = Entries.Select(CloneEntry).ToList();
        nextEntries.Add(CloneEntry(entry));

        _uiDispatcher.Post(() =>
        {
            Entries.Add(entry);
            NewSourceTerm = string.Empty;
            NewTargetTerm = string.Empty;
            NewNote = string.Empty;
            OnPropertyChanged(nameof(HasEntries));
        });

        await PersistGlossaryAsync(nextEntries, cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task DeleteEntryAsync(GlossaryEntry? entry, CancellationToken cancellationToken = default)
    {
        if (entry is null || !Entries.Contains(entry))
        {
            return;
        }

        var nextEntries = Entries
            .Where(e => !ReferenceEquals(e, entry))
            .Select(CloneEntry)
            .ToList();

        _uiDispatcher.Post(() =>
        {
            if (Entries.Remove(entry))
            {
                OnPropertyChanged(nameof(HasEntries));
            }
        });

        await PersistGlossaryAsync(nextEntries, cancellationToken).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SaveEntriesAsync(CancellationToken cancellationToken = default)
    {
        var nextEntries = Entries.Select(CloneEntry).ToList();
        await PersistGlossaryAsync(nextEntries, cancellationToken).ConfigureAwait(false);
    }

    private async Task PersistGlossaryAsync(List<GlossaryEntry> entries, CancellationToken cancellationToken)
    {
        _appState.Config.Glossary = entries;
        await _appState.SaveConfigAsync(cancellationToken).ConfigureAwait(false);
    }

    private static GlossaryEntry CloneEntry(GlossaryEntry entry) => new()
    {
        SourceTerm = entry.SourceTerm,
        TargetTerm = entry.TargetTerm,
        SourceLanguage = entry.SourceLanguage,
        TargetLanguage = entry.TargetLanguage,
        Note = entry.Note,
        IsEnabled = entry.IsEnabled
    };
}
