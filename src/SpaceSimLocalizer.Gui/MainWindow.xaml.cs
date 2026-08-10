using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SpaceSimLocalizer.Core;

namespace SpaceSimLocalizer.Gui;

public partial class MainWindow : Window
{
    private const string RepositoryUrl = "https://github.com/joahpass/SpaceSimLocalizer";
    private readonly SafeInstaller _installer = new();
    private InstallationStatus? _status;
    private IReadOnlyList<LanguagePackDescriptor> _packs = [];
    private LanguagePackDescriptor? SelectedPack => LanguageBox.SelectedItem as LanguagePackDescriptor;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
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
                   "未找到语言包。请重新解压完整发布包，或在高级设置中选择 .sslpack。");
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
    }

    private async Task RefreshStatusAsync()
    {
        var directory = GameDirectoryBox.Text;
        await ExecuteAsync("正在检测游戏…", () =>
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
        BuildText.Text = string.IsNullOrEmpty(_status.ExeSha256)
            ? ""
            : $"Build {SupportedGame.BuildId} · EXE {_status.ExeSha256[..12]}…";
        switch (_status.Kind)
        {
            case InstallationKind.Original:
                GameStateText.Text = "已找到原版 SpaceSim";
                PrimaryButton.Content = SelectedPack is null
                    ? "缺少语言包"
                    : $"应用{SelectedPack.DisplayName}";
                PrimaryButton.IsEnabled = SelectedPack is not null;
                break;
            case InstallationKind.Localized:
                GameStateText.Text = string.IsNullOrWhiteSpace(_status.Locale)
                    ? "语言包已应用"
                    : $"{_status.Locale} 已启用";
                PrimaryButton.Content = SelectedPack is not null
                                        && !string.Equals(SelectedPack.Locale, _status.Locale,
                                            StringComparison.OrdinalIgnoreCase)
                    ? $"切换为{SelectedPack.DisplayName}"
                    : "恢复原版";
                PrimaryButton.IsEnabled = _status.HasBackup;
                break;
            case InstallationKind.Unknown:
                GameStateText.Text = "版本不兼容或文件已修改";
                PrimaryButton.Content = "无法汉化";
                PrimaryButton.IsEnabled = false;
                break;
            default:
                GameStateText.Text = "未找到 SpaceSim";
                PrimaryButton.Content = "选择目录";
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
                $"将备份原版文件并应用“{SelectedPack.DisplayName}”。失败时会自动恢复，是否继续？",
                "应用语言包", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        await ExecuteAsync("正在应用简体中文…", () =>
        {
            var result = _installer.Apply(GameDirectoryBox.Text, ResolvePackPath());
            var verification = _installer.Verify(GameDirectoryBox.Text);
            if (verification.Count > 0)
                throw new InvalidDataException(string.Join(Environment.NewLine, verification));
            return $"{SelectedPack.DisplayName}应用完成：EXE {result.ExeTranslations} 条，资源 {result.AssetTranslations} 条。\n"
                   + "原版备份已保存。现在可以启动游戏。";
        });
        await RefreshStatusAsync();
    }

    private void BrowseGame_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择包含 SpaceSim.exe 的游戏目录",
            InitialDirectory = Directory.Exists(GameDirectoryBox.Text) ? GameDirectoryBox.Text : null
        };
        if (dialog.ShowDialog(this) == true)
            GameDirectoryBox.Text = dialog.FolderName;
    }

    private void BrowsePack_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择 SpaceSim 语言包",
            Filter = "SpaceSim 语言包 (*.sslpack)|*.sslpack|所有文件 (*.*)|*.*"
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
        }
    }

    private async void Scan_Click(object sender, RoutedEventArgs e) =>
        await ExecuteAsync("正在扫描游戏…", () =>
            JsonSerializer.Serialize(GameScanner.Scan(GameDirectoryBox.Text),
                new JsonSerializerOptions { WriteIndented = true }));

    private async void Verify_Click(object sender, RoutedEventArgs e) =>
        await ExecuteAsync("正在验证文件…", () =>
        {
            var failures = _installer.Verify(GameDirectoryBox.Text);
            return failures.Count == 0
                ? "验证通过：EXE、资源包和备份状态正常。"
                : string.Join(Environment.NewLine, failures);
        });

    private async void Restore_Click(object sender, RoutedEventArgs e) => await RestoreAsync();

    private async Task RestoreAsync()
    {
        if (MessageBox.Show(this, "恢复已保存的原版 EXE 和资源包？",
                "恢复原版", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await ExecuteAsync("正在恢复原版…", () =>
        {
            _installer.Restore(GameDirectoryBox.Text);
            return "原版文件已恢复。";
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
            StatusText.Text = "游戏已启动";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        var discovered = GameDiscovery.FindSpaceSim();
        if (discovered is not null) GameDirectoryBox.Text = discovered;
        await RefreshStatusAsync();
    }

    private void Advanced_Click(object sender, RoutedEventArgs e) =>
        AdvancedPanel.Visibility = AdvancedPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;

    private void Language_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_status is not null)
            UpdateStatusCard();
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
                UpdateButton.Content = $"发现 v{latest}";
                if (MessageBox.Show(this, $"发现新版本 v{latest}，打开 GitHub 下载页？",
                        "可用更新", MessageBoxButton.YesNo, MessageBoxImage.Information)
                    == MessageBoxResult.Yes)
                    Process.Start(new ProcessStartInfo(RepositoryUrl + "/releases/latest")
                        { UseShellExecute = true });
            }
            else if (!silent)
                MessageBox.Show(this, "当前已经是最新版本。", "检查更新");
        }
        catch (Exception ex)
        {
            if (!silent)
                MessageBox.Show(this, $"暂时无法检查更新：{ex.Message}", "检查更新");
        }
    }

    private async Task ExecuteAsync(string status, Func<string> action, bool showDialog = true)
    {
        Progress.Visibility = Visibility.Visible;
        StatusText.Text = status;
        PrimaryButton.IsEnabled = false;
        try
        {
            var output = await Task.Run(action);
            OutputText.Text = output;
            StatusText.Text = "完成";
        }
        catch (Exception ex)
        {
            OutputText.Text = ex.ToString();
            StatusText.Text = "失败";
            if (showDialog)
                MessageBox.Show(this, ex.Message, "操作失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Progress.Visibility = Visibility.Collapsed;
            if (_status is not null) UpdateStatusCard();
        }
    }
}
