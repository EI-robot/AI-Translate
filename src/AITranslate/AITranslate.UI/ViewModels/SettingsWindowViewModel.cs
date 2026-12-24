using AITranslate.LLM;
using AITranslate.UI.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AITranslate.UI.ViewModels;

public enum SettingsTab
{
    General,
    Models,
    Scenes,
    Hotkeys,
    Glossary,
    About
}

public sealed partial class SettingsWindowViewModel : ObservableObject, IDisposable
{
    public SettingsWindowViewModel(
        AppStateService appState,
        LlmGateway llmGateway,
        LocalizationService localization,
        IUiDispatcher uiDispatcher)
    {
        General = new GeneralSettingsViewModel(appState, localization, uiDispatcher);
        Providers = new ProvidersSettingsViewModel(appState, llmGateway, localization, uiDispatcher);
        Scenes = new ScenesSettingsViewModel(appState, uiDispatcher);
        Hotkeys = new HotkeysSettingsViewModel(appState, uiDispatcher);
        Glossary = new GlossarySettingsViewModel(appState, uiDispatcher);
    }

    public GeneralSettingsViewModel General { get; }

    public ProvidersSettingsViewModel Providers { get; }

    public ScenesSettingsViewModel Scenes { get; }

    public HotkeysSettingsViewModel Hotkeys { get; }

    public GlossarySettingsViewModel Glossary { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneralTab))]
    [NotifyPropertyChangedFor(nameof(IsModelsTab))]
    [NotifyPropertyChangedFor(nameof(IsScenesTab))]
    [NotifyPropertyChangedFor(nameof(IsHotkeysTab))]
    [NotifyPropertyChangedFor(nameof(IsGlossaryTab))]
    [NotifyPropertyChangedFor(nameof(IsAboutTab))]
    private SettingsTab _selectedTab = SettingsTab.Models;

    public bool IsGeneralTab => SelectedTab == SettingsTab.General;

    public bool IsModelsTab => SelectedTab == SettingsTab.Models;

    public bool IsScenesTab => SelectedTab == SettingsTab.Scenes;

    public bool IsHotkeysTab => SelectedTab == SettingsTab.Hotkeys;

    public bool IsGlossaryTab => SelectedTab == SettingsTab.Glossary;

    public bool IsAboutTab => SelectedTab == SettingsTab.About;

    [RelayCommand]
    private void SelectTab(SettingsTab tab)
    {
        SelectedTab = tab;
    }

    public void Dispose()
    {
        General.Dispose();
        Providers.Dispose();
        Hotkeys.Dispose();
    }
}
