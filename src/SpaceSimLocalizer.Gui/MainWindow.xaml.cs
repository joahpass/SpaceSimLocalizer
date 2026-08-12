using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using SpaceSimLocalizer.Core;

namespace SpaceSimLocalizer.Gui;

public partial class MainWindow : Window
{
    private const string RepositoryUrl = "https://github.com/joahpass/SpaceSimLocalizer";
    private static readonly string UiLanguagePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SpaceSimLocalizer", "ui-language.txt");
    private readonly SafeInstaller _installer = new();
    private InstallationStatus? _status;
    private IReadOnlyList<LanguagePackDescriptor> _packs = [];
    private bool _synchronizingLanguage;
    private bool _isEnglish;
    private string _currentPageKey = "PageOverview";
    private LanguagePackDescriptor? SelectedPack => LanguageBox.SelectedItem as LanguagePackDescriptor;

    private string T(string key) => TryFindResource(key)?.ToString() ?? key;
    private string F(string key, params object?[] args) =>
        string.Format(T(key), args);

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            try
            {
                if (File.Exists(UiLanguagePath)
                    && string.Equals(File.ReadAllText(UiLanguagePath).Trim(), "en-US",
                        StringComparison.OrdinalIgnoreCase))
                    SetUiLanguage(english: true, persist: false);
            }
            catch
            {
                // UI language persistence is optional and must never block startup.
            }
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1,
                TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
            var discovered = GameDiscovery.FindSpaceSim();
            GameDirectoryBox.Text = discovered ?? Environment.CurrentDirectory;
            LoadLanguagePacks();
            await RefreshStatusAsync();
            if (CheckUpdatesBox.IsChecked == true)
                _ = CheckForUpdatesAsync(silent: true);
        };
    }

    private string ResolvePackPath()
    {
        if (SelectedPack is not null)
            return SelectedPack.Path;
        if (File.Exists(LanguagePackBox.Text))
            return Path.GetFullPath(LanguagePackBox.Text);
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "SpaceSim-zh-CN.sslpack"),
            Path.Combine(AppContext.BaseDirectory, "SpaceSim-zh-CN-deepseek-ui-safe.sslpack")
        };
        return candidates.FirstOrDefault(File.Exists)
               ?? throw new FileNotFoundException(
                   T("PackNotFound"));
    }

    private void LoadLanguagePacks(LanguagePackDescriptor? select = null)
    {
        _packs = LanguagePackDiscovery.Find(
            AppContext.BaseDirectory,
            Path.Combine(AppContext.BaseDirectory, "packs"));
        LanguageBox.ItemsSource = _packs;
        LanguageBox.SelectedItem = select is null
            ? _packs.FirstOrDefault(pack =>
                  string.Equals(pack.Locale, _status?.Locale, StringComparison.OrdinalIgnoreCase))
              ?? _packs.FirstOrDefault(pack =>
                  string.Equals(pack.Locale, "zh-CN", StringComparison.OrdinalIgnoreCase))
              ?? _packs.FirstOrDefault()
            : _packs.FirstOrDefault(pack =>
                  string.Equals(pack.Path, select.Path, StringComparison.OrdinalIgnoreCase))
              ?? select;
        LanguagePageBox.ItemsSource = _packs;
        LanguagePageBox.SelectedItem = LanguageBox.SelectedItem;
    }

    private async Task RefreshStatusAsync()
    {
        var directory = GameDirectoryBox.Text;
        await ExecuteAsync(T("StatusDetecting"), () =>
        {
            _status = _installer.GetStatus(directory);
            Dispatcher.Invoke(UpdateStatusCard);
            return _status.Message;
        }, showDialog: false);
    }

    private void UpdateStatusCard()
    {
        if (_status is null) return;
        GamePathText.Text = _status.GameDirectory;
        LanguageMetricValue.Text = SelectedPack?.DisplayName
                                   ?? (_status.Locale ?? T("NotSelected"));
        BackupMetricValue.Text = _status.HasBackup ? T("BackupAvailable") : T("BackupMissing");
        BuildText.Text = string.IsNullOrEmpty(_status.ExeSha256)
            ? ""
            : $"Build {SupportedGame.BuildId} · EXE {_status.ExeSha256[..12]}…";
        switch (_status.Kind)
        {
            case InstallationKind.Original:
                GameMetricValue.Text = T("OriginalReady");
                PrimaryButton.Content = SelectedPack is null
                    ? T("MissingPack")
                    : F("ApplyFormat", SelectedPack.DisplayName);
                PrimaryButton.IsEnabled = SelectedPack is not null;
                break;
            case InstallationKind.Localized:
                GameMetricValue.Text = string.IsNullOrWhiteSpace(_status.Locale)
                    ? T("PackApplied")
                    : T("LocalizationEnabled");
                LanguageMetricValue.Text = SelectedPack is not null
                                           && string.Equals(SelectedPack.Locale, _status.Locale,
                                               StringComparison.OrdinalIgnoreCase)
                    ? SelectedPack.DisplayName
                    : _status.Locale ?? T("Applied");
                PrimaryButton.Content = SelectedPack is not null
                                        && !string.Equals(SelectedPack.Locale, _status.Locale,
                                            StringComparison.OrdinalIgnoreCase)
                    ? F("SwitchFormat", SelectedPack.DisplayName)
                    : T("RestoreOriginal");
                PrimaryButton.IsEnabled = _status.HasBackup;
                break;
            case InstallationKind.Unknown:
                GameMetricValue.Text = T("VersionUnsupported");
                PrimaryButton.Content = T("CannotLocalize");
                PrimaryButton.IsEnabled = false;
                break;
            default:
                GameMetricValue.Text = T("GameNotFound");
                PrimaryButton.Content = T("ChooseDirectory");
                PrimaryButton.IsEnabled = true;
                break;
        }
    }

    private async void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (_status?.Kind == InstallationKind.Missing)
        {
            BrowseGame_Click(sender, e);
            await RefreshStatusAsync();
            return;
        }
        if (_status?.Kind == InstallationKind.Localized
            && (SelectedPack is null
                || string.Equals(SelectedPack.Locale, _status.Locale,
                    StringComparison.OrdinalIgnoreCase)))
        {
            await RestoreAsync();
            return;
        }
        if (_status?.Kind is not (InstallationKind.Original or InstallationKind.Localized)
            || SelectedPack is null) return;
        if (MessageBox.Show(this,
                F("ApplyConfirmFormat", SelectedPack.DisplayName),
                T("ApplyPackTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        await ExecuteAsync(F("ApplyingFormat", SelectedPack.DisplayName), () =>
        {
            var result = _installer.Apply(GameDirectoryBox.Text, ResolvePackPath());
            var verification = _installer.Verify(GameDirectoryBox.Text);
            if (verification.Count > 0)
                throw new InvalidDataException(string.Join(Environment.NewLine, verification));
            return F("ApplyResultFormat", SelectedPack.DisplayName,
                       result.ExeTranslations, result.AssetTranslations)
                   + Environment.NewLine + T("BackupSaved");
        });
        await RefreshStatusAsync();
    }

    private void BrowseGame_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = T("FolderDialogTitle"),
            InitialDirectory = Directory.Exists(GameDirectoryBox.Text) ? GameDirectoryBox.Text : null
        };
        if (dialog.ShowDialog(this) == true)
            GameDirectoryBox.Text = dialog.FolderName;
    }

    private void BrowsePack_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = T("PackDialogTitle"),
            Filter = T("PackFilter")
        };
        if (dialog.ShowDialog(this) == true)
        {
            LanguagePackBox.Text = dialog.FileName;
            var descriptor = LanguagePack.ReadDescriptor(dialog.FileName);
            _packs = _packs.Concat([descriptor])
                .DistinctBy(pack => pack.Path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            LanguageBox.ItemsSource = _packs;
            LanguageBox.SelectedItem = descriptor;
            LanguagePageBox.ItemsSource = _packs;
            LanguagePageBox.SelectedItem = descriptor;
        }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) =>
        await ExecuteAsync(T("Scanning"), () =>
            JsonSerializer.Serialize(GameScanner.Scan(GameDirectoryBox.Text),
                new JsonSerializerOptions { WriteIndented = true }));

    private async void Verify_Click(object sender, RoutedEventArgs e) =>
        await ExecuteAsync(T("Verifying"), () =>
        {
            var failures = _installer.Verify(GameDirectoryBox.Text);
            return failures.Count == 0
                ? T("VerifySuccess")
                : string.Join(Environment.NewLine, failures);
        });

    private async void Restore_Click(object sender, RoutedEventArgs e) => await RestoreAsync();

    private async void ExportDiagnostic_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = T("DiagnosticDialogTitle"),
            Filter = "JSON (*.json)|*.json",
            FileName = $"SpaceSimLocalizer-diagnostic-{DateTime.Now:yyyyMMdd-HHmmss}.json"
        };
        if (dialog.ShowDialog(this) != true) return;
        await ExecuteAsync(T("Verifying"), () =>
        {
            var report = _installer.CreateDiagnostic(
                GameDirectoryBox.Text, SelectedPack?.Path);
            QualityAndAudit.WriteJson(dialog.FileName, report);
            return F("DiagnosticDoneFormat", dialog.FileName);
        });
    }

    private async Task RestoreAsync()
    {
        if (MessageBox.Show(this, T("RestoreConfirm"),
                T("RestoreOriginal"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await ExecuteAsync(T("Restoring"), () =>
        {
            _installer.Restore(GameDirectoryBox.Text);
            return T("RestoreDone");
        });
        await RefreshStatusAsync();
    }

    private void Launch_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var exe = Path.Combine(GameDirectoryBox.Text, "SpaceSim.exe");
            Process.Start(new ProcessStartInfo(exe)
            {
                WorkingDirectory = GameDirectoryBox.Text,
                UseShellExecute = true
            });
            StatusText.Text = T("GameLaunched");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, T("LaunchFailed"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        var discovered = GameDiscovery.FindSpaceSim();
        if (discovered is not null) GameDirectoryBox.Text = discovered;
        await RefreshStatusAsync();
    }

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_synchronizingLanguage)
        {
            _synchronizingLanguage = true;
            LanguagePageBox.SelectedItem = LanguageBox.SelectedItem;
            _synchronizingLanguage = false;
        }
        if (_status is not null)
            UpdateStatusCard();
    }

    private void LanguagePage_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_synchronizingLanguage) return;
        _synchronizingLanguage = true;
        LanguageBox.SelectedItem = LanguagePageBox.SelectedItem;
        _synchronizingLanguage = false;
        if (_status is not null)
            UpdateStatusCard();
    }

    private void ApplySelectedLanguage_Click(object sender, RoutedEventArgs e) =>
        Primary_Click(sender, e);

    private void OverviewNav_Click(object sender, RoutedEventArgs e) =>
        ShowView(OverviewView, "PageOverview", OverviewNavButton);

    private void LanguageNav_Click(object sender, RoutedEventArgs e) =>
        ShowView(LanguageView, "PageLanguage", LanguageNavButton);

    private void DiagnosticsNav_Click(object sender, RoutedEventArgs e) =>
        ShowView(DiagnosticsView, "PageDiagnostics", DiagnosticsNavButton);

    private void ShowView(FrameworkElement view, string pageKey, Button activeButton)
    {
        OverviewView.Visibility = view == OverviewView ? Visibility.Visible : Visibility.Collapsed;
        LanguageView.Visibility = view == LanguageView ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsView.Visibility = view == DiagnosticsView ? Visibility.Visible : Visibility.Collapsed;
        _currentPageKey = pageKey;
        PageTitleText.Text = T(pageKey);

        foreach (var button in new[]
                 {
                     OverviewNavButton, LanguageNavButton, DiagnosticsNavButton
                 })
        {
            button.ClearValue(BackgroundProperty);
            button.ClearValue(ForegroundProperty);
            button.ClearValue(FontWeightProperty);
        }

        activeButton.Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xE8, 0xF8));
        activeButton.Foreground = new SolidColorBrush(Color.FromRgb(0x58, 0x43, 0xB1));
        activeButton.FontWeight = FontWeights.SemiBold;

        view.Opacity = 0;
        if (view.RenderTransform is TranslateTransform translate)
        {
            translate.X = 12;
            translate.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
        }
        view.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
    }

    private void ToggleUiLanguage_Click(object sender, RoutedEventArgs e)
        => SetUiLanguage(!_isEnglish, persist: true);

    private void SetUiLanguage(bool english, bool persist)
    {
        _isEnglish = english;
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        dictionaries.Clear();
        dictionaries.Add(new ResourceDictionary
        {
            Source = new Uri(
                _isEnglish
                    ? "Resources/Strings.en-US.xaml"
                    : "Resources/Strings.zh-CN.xaml",
                UriKind.Relative)
        });

        UiLanguageButton.Content = _isEnglish ? "中文" : "English";
        PageTitleText.Text = T(_currentPageKey);
        UpdateButton.Content = T("CheckUpdate");
        if (Progress.Visibility != Visibility.Visible)
            StatusText.Text = T("Ready");
        if (_status is not null)
            UpdateStatusCard();

        if (!persist) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(UiLanguagePath)!);
            File.WriteAllText(UiLanguagePath, _isEnglish ? "en-US" : "zh-CN");
        }
        catch
        {
            // A read-only profile should not prevent the language from changing now.
        }
    }

    private async void Update_Click(object sender, RoutedEventArgs e) =>
        await CheckForUpdatesAsync(silent: false);

    private async Task CheckForUpdatesAsync(bool silent)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SpaceSimLocalizer/1.0");
            var json = await client.GetStringAsync(
                "https://api.github.com/repos/joahpass/SpaceSimLocalizer/releases/latest");
            using var document = JsonDocument.Parse(json);
            var tag = document.RootElement.GetProperty("tag_name").GetString()?.TrimStart('v');
            var current = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0);
            if (Version.TryParse(tag, out var latest) && latest > current)
            {
                UpdateButton.Content = F("UpdateFoundFormat", latest);
                if (MessageBox.Show(this, F("UpdatePromptFormat", latest),
                        T("UpdateAvailable"), MessageBoxButton.YesNo, MessageBoxImage.Information)
                    == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo(RepositoryUrl + "/releases/latest")
                        { UseShellExecute = true });
            }
            else if (!silent)
                MessageBox.Show(this, T("UpToDate"), T("CheckUpdate"));
        }
        catch (Exception ex)
        {
            if (!silent)
                MessageBox.Show(this, F("UpdateFailedFormat", ex.Message), T("CheckUpdate"));
        }
    }

    private async Task ExecuteAsync(string status, Func<string> action, bool showDialog = true)
    {
        Progress.Visibility = Visibility.Visible;
        StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xA5, 0x6A, 0x18));
        StatusText.Text = status;
        PrimaryButton.IsEnabled = false;
        try
        {
            var output = await Task.Run(action);
            OutputText.Text = output;
            StatusText.Text = T("Completed");
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0x2E, 0x8B, 0x68));
        }
        catch (Exception ex)
        {
            OutputText.Text = ex.ToString();
            StatusText.Text = T("Failed");
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xB9, 0x4B, 0x5A));
            if (showDialog)
                MessageBox.Show(this, ex.Message, T("OperationFailed"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            if (_status is not null) UpdateStatusCard();
        }
    }
}
