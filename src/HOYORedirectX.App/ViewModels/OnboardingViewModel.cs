using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HOYORedirectX.App.Services;
using HOYORedirectX.Core.Config;

namespace HOYORedirectX.App.ViewModels;

public partial class OnboardingViewModel : ObservableObject
{
    private readonly ConfigService _config;
    private readonly Action _onAutoDetect;

    [ObservableProperty] private bool _isVisible;
    [ObservableProperty] private int _step = 1;

    public string StepTitle => Step switch
    {
        1 => LocalizationService.Get("OnboardStep1Title"),
        2 => LocalizationService.Get("OnboardStep2Title"),
        _ => LocalizationService.Get("OnboardStep3Title")
    };

    public string StepDesc => Step switch
    {
        1 => LocalizationService.Get("OnboardStep1Desc"),
        2 => LocalizationService.Get("OnboardStep2Desc"),
        _ => LocalizationService.Get("OnboardStep3Desc")
    };

    public string NextText => Step < 3
        ? LocalizationService.Get("OnboardNext")
        : LocalizationService.Get("OnboardFinish");

    public OnboardingViewModel(ConfigService config, Action onAutoDetect)
    {
        _config = config;
        _onAutoDetect = onAutoDetect;
        LocalizationService.LanguageChanged += RefreshLocalizedTexts;
    }

    public void RefreshLocalizedTexts()
    {
        OnPropertyChanged(nameof(StepTitle));
        OnPropertyChanged(nameof(StepDesc));
        OnPropertyChanged(nameof(NextText));
    }

    partial void OnStepChanged(int value) => RefreshLocalizedTexts();

    [RelayCommand]
    private void Next()
    {
        if (Step == 1)
        {
            _onAutoDetect();
            Step = 2;
        }
        else if (Step == 2)
        {
            Step = 3;
        }
        else
        {
            Finish();
        }
    }

    [RelayCommand]
    private void Finish()
    {
        IsVisible = false;
        _config.Data.OnboardingCompleted = true;
        _config.Save();
    }
}
