using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace SanalTerazi;

public partial class MainWindow : Window
{
    private sealed class Settings
    {
        public int Port { get; set; } = 4001;
        public int Decimals { get; set; } = 3;
        public int Mode { get; set; } = 0;   // 0 sürekli, 1 istek, 2 stabil olunca
        public int Eol { get; set; } = 0;    // 0 CR, 1 CRLF
    }

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SanalTerazi", "settings.json");

    private readonly ScaleServer _server = new();
    private readonly Random _rnd = new();
    private readonly DispatcherTimer _simTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private readonly DispatcherTimer _sendTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private Settings _settings = new();

    // Eski sürümler ayarları yanlış yazılmış "SamalTerazi" klasörüne kaydediyordu; bir kereliğine taşı.
    private static void MigrateOldSettings()
    {
        try
        {
            var oldDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SamalTerazi");
            var oldPath = Path.Combine(oldDir, "settings.json");
            if (!File.Exists(oldPath) || File.Exists(SettingsPath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.Move(oldPath, SettingsPath);
            if (!Directory.EnumerateFileSystemEntries(oldDir).Any()) Directory.Delete(oldDir);
        }
        catch { }
    }

    // Tartım durumu (UI thread'de yazılır, sunucu thread'inden okunur)
    private volatile string _frame = "0.000 kg\r";
    private double _gross, _tare, _target, _start;
    private bool _stable = true;
    private DateTime _simStart;
    private double _simDuration;

    public MainWindow()
    {
        InitializeComponent();
        LoadSettings();

        _simTimer.Tick += SimTick;
        _sendTimer.Tick += (_, _) => { if (_settings.Mode == 0 && _server.IsRunning) _server.Broadcast(_frame); };
        _server.FrameProvider = () => _frame;
        _server.Log += msg => Dispatcher.BeginInvoke(() => AddLog(msg));
        _server.ClientCountChanged += n => Dispatcher.BeginInvoke(() => UpdateConn(n));

        IpText.Text = string.Join(Environment.NewLine, GetLocalIps());
        PortBox.Text = _settings.Port.ToString();
        DecimalsBox.SelectedIndex = _settings.Decimals == 2 ? 0 : 1;
        ModeBox.SelectedIndex = _settings.Mode;
        EolBox.SelectedIndex = _settings.Eol;
        Render();

        var ver = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Sürüm {ver?.ToString(3)}";
        CopyrightText.Text = $"© {DateTime.Now.Year} MECOPOS";

        Loaded += (_, _) => StartServer();
    }

    private void Link_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch { }
        e.Handled = true;
    }

    // ---------------- Tartım simülasyonu ----------------

    private void Range_Click(object sender, RoutedEventArgs e)
    {
        var parts = ((string)((Button)sender).Tag).Split(',');
        double min = double.Parse(parts[0], CultureInfo.InvariantCulture);
        double max = double.Parse(parts[1], CultureInfo.InvariantCulture);
        // 0-1 aralığında çok küçük değer çıkmasın
        if (min == 0) min = 0.05;
        Weigh(min + _rnd.NextDouble() * (max - min));
    }

    private void Manual_Click(object sender, RoutedEventArgs e) => WeighManual();

    private void ManualBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) WeighManual();
    }

    private void WeighManual()
    {
        var txt = ManualBox.Text.Trim().Replace(',', '.');
        if (!double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out var kg) || kg < 0 || kg > 999)
        {
            AddLog("Geçersiz ağırlık: " + ManualBox.Text);
            return;
        }
        Weigh(kg);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        ManualBox.Clear();
        Weigh(0);
    }

    private void Tare_Click(object sender, RoutedEventArgs e)
    {
        _tare = _tare > 0 && Math.Abs(_gross - _tare) < 0.0005 ? 0 : _gross;
        Render();
        AddLog(_tare > 0 ? $"Dara alındı: {Fmt(_tare)} kg" : "Dara sıfırlandı");
    }

    private void Weigh(double kg)
    {
        _start = _gross;
        _target = Math.Round(kg, 3);
        _stable = false;
        _simStart = DateTime.Now;
        _simDuration = 0.6 + _rnd.NextDouble() * 0.5;   // 0.6 - 1.1 sn
        AnimateItem(_target);
        _simTimer.Start();
    }

    private void SimTick(object? sender, EventArgs e)
    {
        double t = (DateTime.Now - _simStart).TotalSeconds;
        if (t >= _simDuration)
        {
            _gross = _target;
            _stable = true;
            _simTimer.Stop();
            Render();
            if (_settings.Mode == 2 && _server.IsRunning) _server.Broadcast(_frame);
            return;
        }
        // Sönümlü salınım + küçük gürültü: önce aşar, sonra oturur
        double p = t / _simDuration;
        double delta = _target - _start;
        double osc = Math.Exp(-5 * p) * Math.Cos(p * Math.PI * 4);
        double noise = (_rnd.NextDouble() - 0.5) * Math.Max(0.004, Math.Abs(delta) * 0.02) * (1 - p);
        _gross = Math.Max(0, _target - delta * osc + noise);
        Render();
    }

    private void Render()
    {
        double net = _gross - _tare;
        string w = Fmt(net);
        Lcd.Text = w;
        _frame = w + " kg" + (_settings.Eol == 1 ? "\r\n" : "\r");

        var on = new SolidColorBrush(Color.FromRgb(0x5C, 0xFF, 0x6A));
        var off = new SolidColorBrush(Color.FromRgb(0x17, 0x3A, 0x1A));
        StableInd.Foreground = _stable ? on : off;
        ZeroInd.Foreground = Math.Abs(_gross) < 0.0005 ? on : off;
        NetInd.Foreground = _tare > 0 ? on : off;

        SampleText.Text = _frame.Replace("\r", "<CR>").Replace("\n", "<LF>");
    }

    private string Fmt(double kg)
    {
        int d = _settings.Decimals;
        // Gerçek terazi gibi bölüntüye yuvarla (3 hane: 5 g, 2 hane: 10 g)
        double step = d == 3 ? 0.005 : 0.01;
        double q = Math.Round(kg / step) * step;
        if (Math.Abs(q) < step / 2) q = 0;
        return q.ToString("F" + d, CultureInfo.InvariantCulture);
    }

    private void AnimateItem(double kg)
    {
        // Kefe ağırlığa göre biraz çöker
        double sink = Math.Min(10, kg * 1.2);
        PlatterMove.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(sink, TimeSpan.FromMilliseconds(500)) { EasingFunction = new ElasticEase { Oscillations = 2, Springiness = 4 } });

        if (kg <= 0)
        {
            ItemBox.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(250)));
            ItemMove.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-60, TimeSpan.FromMilliseconds(250)));
            return;
        }

        // Kutu boyutu ağırlığa göre
        double s = 0.55 + Math.Min(1, kg / 10) * 0.45;
        ItemBox.Width = 200 * s;
        ItemBox.Height = 130 * s;
        Canvas.SetLeft(ItemBox, 320 - ItemBox.Width / 2);
        Canvas.SetTop(ItemBox, 234 - ItemBox.Height);
        ItemLabel.Text = "~" + kg.ToString("0.#", CultureInfo.InvariantCulture) + " kg";

        ItemBox.Opacity = 1;
        ItemBox.BeginAnimation(OpacityProperty, null);
        var drop = new DoubleAnimationUsingKeyFrames();
        drop.KeyFrames.Add(new DiscreteDoubleKeyFrame(-220, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        drop.KeyFrames.Add(new EasingDoubleKeyFrame(sink, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(450)),
            new BounceEase { Bounces = 2, Bounciness = 3, EasingMode = EasingMode.EaseOut }));
        ItemMove.BeginAnimation(TranslateTransform.YProperty, drop);
    }

    // ---------------- Sunucu ----------------

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_server.IsRunning) StopServer();
        else
        {
            if (!int.TryParse(PortBox.Text.Trim(), out var port) || port < 1 || port > 65535)
            {
                AddLog("Geçersiz port");
                return;
            }
            _settings.Port = port;
            SaveSettings();
            StartServer();
        }
    }

    private void StartServer()
    {
        try
        {
            _server.Start(_settings.Port);
            _sendTimer.Start();
            StartBtn.Content = "Sunucuyu Durdur";
            StartBtn.Background = new SolidColorBrush(Color.FromRgb(0xC0, 0x39, 0x2B));
            PortBox.IsEnabled = false;
            UpdateConn(0);
        }
        catch (Exception ex)
        {
            AddLog($"Port {_settings.Port} açılamadı: {ex.Message}");
            _server.Stop();
        }
    }

    private void StopServer()
    {
        _sendTimer.Stop();
        _server.Stop();
        StartBtn.Content = "Sunucuyu Başlat";
        StartBtn.Background = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        PortBox.IsEnabled = true;
        ConnLed.Fill = new SolidColorBrush(Color.FromRgb(0x4A, 0x20, 0x20));
        ConnText.Text = "kapalı";
    }

    private void UpdateConn(int clients)
    {
        if (!_server.IsRunning) return;
        ConnLed.Fill = new SolidColorBrush(clients > 0 ? Color.FromRgb(0x22, 0xC5, 0x5E) : Color.FromRgb(0xF5, 0x9E, 0x0B));
        ConnText.Text = clients > 0 ? $"{clients} bağlantı" : $"port {_settings.Port}";
    }

    private void Format_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        _settings.Decimals = DecimalsBox.SelectedIndex == 0 ? 2 : 3;
        _settings.Mode = ModeBox.SelectedIndex;
        _settings.Eol = EolBox.SelectedIndex;
        SaveSettings();
        Render();
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_server.IsRunning) _server.Stop();
    }

    // ---------------- Yardımcılar ----------------

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    // Windows 10/11 başlık çubuğunu koyu temaya al
    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int on = 1;
        DwmSetWindowAttribute(hwnd, 20, ref on, sizeof(int));          // DWMWA_USE_IMMERSIVE_DARK_MODE
        int caption = 0x001B1410;                                        // COLORREF (BGR) = #10141B
        DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));     // DWMWA_CAPTION_COLOR (Win11)
    }

    private static IEnumerable<string> GetLocalIps()
    {
        var ips = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a.Address))
            .Select(a => a.Address.ToString())
            .Distinct()
            .ToList();
        return ips.Count > 0 ? ips : new List<string> { "127.0.0.1" };
    }

    private void AddLog(string msg)
    {
        LogBox.AppendText($"{DateTime.Now:HH:mm:ss}  {msg}{Environment.NewLine}");
        LogBox.ScrollToEnd();
    }

    private void LoadSettings()
    {
        MigrateOldSettings();
        try
        {
            if (File.Exists(SettingsPath))
                _settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsPath)) ?? new();
        }
        catch { _settings = new(); }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(_settings));
        }
        catch { }
    }
}
