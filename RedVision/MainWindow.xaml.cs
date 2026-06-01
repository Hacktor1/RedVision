using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Microsoft.Win32;
using MessageBox = System.Windows.MessageBox;
using WpfColor = System.Windows.Media.Color;

namespace RedVision
{
    public partial class MainWindow : Window
    {
        // ═══════════════════════════════════════════════════════════════════
        // WinAPI – Magnification
        // ═══════════════════════════════════════════════════════════════════
        [DllImport("magnification.dll")] public static extern bool MagInitialize();
        [DllImport("magnification.dll")] public static extern bool MagUninitialize();
        [DllImport("magnification.dll")] public static extern bool MagSetFullscreenColorEffect(ref MAGCOLORMATRIX pEffect);

        // ═══════════════════════════════════════════════════════════════════
        // WinAPI – Hotkey
        // ═══════════════════════════════════════════════════════════════════
        [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        // ═══════════════════════════════════════════════════════════════════
        // WinAPI – Kurzor (SetSystemCursor nahradí systémový kurzor v paměti)
        // ═══════════════════════════════════════════════════════════════════
        [DllImport("user32.dll")] private static extern bool SetSystemCursor(IntPtr hcur, uint id);
        [DllImport("user32.dll")] private static extern IntPtr LoadCursor(IntPtr hInstance, int lpCursorName);
        [DllImport("user32.dll")] private static extern IntPtr CopyIcon(IntPtr hIcon);
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);
        [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);
        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, IntPtr pvParam, uint fWinIni);

        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr hObject);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, IntPtr lpvBits);

        private const uint SPI_SETCURSORS     = 0x0057;
        private const uint SPIF_UPDATEINIFILE = 0x0001;
        private const uint SPIF_SENDCHANGE    = 0x0002;

        // OCR_ konstanty – ID každého systémového kurzoru
        // viz https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setsystemcursor
        private static readonly uint[] SystemCursorIds = new uint[]
        {
            32512, // OCR_NORMAL      – šipka
            32513, // OCR_IBEAM       – text
            32514, // OCR_WAIT        – přesýpací hodiny / kolečko
            32515, // OCR_CROSS       – křížek
            32516, // OCR_UP          – šipka nahoru
            32640, // OCR_SIZE        – resize (obsolete = SizeAll)
            32641, // OCR_ICON        – (obsolete)
            32642, // OCR_SIZENWSE    – resize ↖↘
            32643, // OCR_SIZENESW    – resize ↗↙
            32644, // OCR_SIZEWE      – resize ↔
            32645, // OCR_SIZENS      – resize ↕
            32646, // OCR_SIZEALL     – přesunout ✥
            32648, // OCR_NO          – zakázáno 🚫
            32649, // OCR_HAND        – ruka / odkaz
            32650, // OCR_APPSTARTING – šipka + kolečko
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct ICONINFO
        {
            public bool   fIcon;
            public int    xHotspot;
            public int    yHotspot;
            public IntPtr hbmMask;
            public IntPtr hbmColor;
        }

        // ═══════════════════════════════════════════════════════════════════
        // MAGCOLORMATRIX
        // ═══════════════════════════════════════════════════════════════════
        [StructLayout(LayoutKind.Sequential)]
        public struct MAGCOLORMATRIX
        {
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 25)]
            public float[] transform;
        }

        // Čistě červená: R+G+B vstupu → R výstup, G a B výstup = 0
        private static readonly MAGCOLORMATRIX RedMatrixPure = new MAGCOLORMATRIX
        {
            transform = new float[]
            {
            // R_out  G_out  B_out  A_out  offset
               1.0f,  0.0f,  0.0f,  0.0f,  0.0f,  // R_in
               0.0f,  0.0f,  0.0f,  0.0f,  0.0f,  // G_in
               0.0f,  0.0f,  0.0f,  0.0f,  0.0f,  // B_in
               0.0f,  0.0f,  0.0f,  1.0f,  0.0f,  // A_in
               0.0f,  0.0f,  0.0f,  0.0f,  1.0f   // offset
            }
        };

        private static readonly MAGCOLORMATRIX IdentityMatrix = new MAGCOLORMATRIX
        {
            transform = new float[]
            {
               1.0f,  0.0f,  0.0f,  0.0f,  0.0f,
               0.0f,  1.0f,  0.0f,  0.0f,  0.0f,
               0.0f,  0.0f,  1.0f,  0.0f,  0.0f,
               0.0f,  0.0f,  0.0f,  1.0f,  0.0f,
               0.0f,  0.0f,  0.0f,  0.0f,  1.0f
            }
        };

        private MAGCOLORMATRIX _activeRedMatrix => RedMatrixPure;

        // ═══════════════════════════════════════════════════════════════════
        // Konstanty – Hotkey
        // ═══════════════════════════════════════════════════════════════════
        private const int  HOTKEY_ID   = 9000;
        private const int  WM_HOTKEY   = 0x0312;
        private const uint MOD_ALT     = 0x0001;
        private const uint MOD_CONTROL = 0x0002;
        private const uint MOD_SHIFT   = 0x0004;

        // ═══════════════════════════════════════════════════════════════════
        // Pole třídy
        // ═══════════════════════════════════════════════════════════════════
        private System.Windows.Forms.NotifyIcon _notifyIcon;
        private IntPtr     _windowHandle;
        private HwndSource _hwndSource;
        private bool _isExplicitClose   = false;
        private bool _isLoadingSettings = true;

        private string _language        = "EN";
        private int    _activationCount = 0;

        private const string GitHubRepo      = "Hacktor1/RedVision";
        private const string GitHubApiLatest = "https://api.github.com/repos/" + GitHubRepo + "/releases/latest";
        private string _downloadUrl       = null;
        private string _latestVersion     = null;
        private bool   _isUpdateAvailable = false;

        private static Mutex          _mutex;
        private const  string         MutexName = "RedVision_SingleInstance_2A4F8C";
        private NamedPipeServerStream _pipeServer;
        private TextBlock             _txtMainBtn;

        // ═══════════════════════════════════════════════════════════════════
        // Lokalizace
        // ═══════════════════════════════════════════════════════════════════
        private static readonly Dictionary<string, Dictionary<string, string>> Loc =
            new Dictionary<string, Dictionary<string, string>>
        {
            ["EN"] = new Dictionary<string, string>
            {
                ["TrayInfo"]        = "Application runs in the background tray.",
                ["Back"]            = "⬅ Back",
                ["Settings"]        = "Settings",
                ["Interface"]       = "Interface & Display",
                ["Language"]        = "Language:",
                ["Startup"]         = "Run at Windows startup",
                ["Hotkey"]          = "Global Hotkey",
                ["ActivationKey"]   = "Activation Key:",
                ["Activate"]        = "ACTIVATE",
                ["Deactivate"]      = "DEACTIVATE",
                ["RedOn"]           = "Red Mode ACTIVE",
                ["RedOff"]          = "Red Mode disabled",
                ["Install"]         = "Install",
                ["UpToDate"]        = "Up to date",
                ["Downloading"]     = "Downloading...",
                ["Error"]           = "Error",
                ["Latest"]          = "You have the latest version.",
                ["NoConnection"]    = "Could not connect to server.",
                ["EmptyKey"]        = "Activation key cannot be empty. Defaulting to 'R'.",
                ["Version"]         = "Version 1.2.0",
                ["Stats"]           = "Total activations: {0}",
                ["UpdateAvailable"] = "New version {0} available!",
                ["MagInitFail"]     = "Failed to initialize magnification API. Application will exit.",
                ["ColorEffectFail"] = "Failed to apply color effect."
            },
            ["CS"] = new Dictionary<string, string>
            {
                ["TrayInfo"]        = "Aplikace běží na pozadí v systémové liště.",
                ["Back"]            = "⬅ Zpět",
                ["Settings"]        = "Nastavení",
                ["Interface"]       = "Rozhraní a zobrazení",
                ["Language"]        = "Jazyk:",
                ["Startup"]         = "Spouštět při startu Windows",
                ["Hotkey"]          = "Klávesová zkratka",
                ["ActivationKey"]   = "Aktivační klávesa:",
                ["Activate"]        = "AKTIVOVAT",
                ["Deactivate"]      = "DEAKTIVOVAT",
                ["RedOn"]           = "Červený režim AKTIVNÍ",
                ["RedOff"]          = "Červený režim vypnut",
                ["Install"]         = "Instalovat",
                ["UpToDate"]        = "Aktuální",
                ["Downloading"]     = "Stahování...",
                ["Error"]           = "Chyba",
                ["Latest"]          = "Máte nainstalovanou nejnovější verzi.",
                ["NoConnection"]    = "Nepodařilo se spojit se serverem.",
                ["EmptyKey"]        = "Aktivační klávesa nemůže být prázdná. Nastavuji výchozí 'R'.",
                ["Version"]         = "Verze 1.2.0",
                ["Stats"]           = "Celkem aktivací: {0}",
                ["UpdateAvailable"] = "Nová verze {0} je k dispozici!",
                ["MagInitFail"]     = "Selhala inicializace magnification API. Aplikace bude ukončena.",
                ["ColorEffectFail"] = "Selhalo aplikování barevného efektu."
            }
        };

        // ═══════════════════════════════════════════════════════════════════
        // KONSTRUKTOR
        // ═══════════════════════════════════════════════════════════════════
        public MainWindow()
        {
            _mutex = new Mutex(true, MutexName, out bool createdNew);
            if (!createdNew)
            {
                try
                {
                    using var client = new System.IO.Pipes.NamedPipeClientStream(".", MutexName, PipeDirection.Out);
                    client.Connect(500);
                    using var writer = new StreamWriter(client);
                    writer.Write("SHOW");
                }
                catch { }
                System.Windows.Application.Current.Shutdown();
                return;
            }

            InitializeComponent();

            if (!MagInitialize())
            {
                ShowCustomError(L("MagInitFail"));
                System.Windows.Application.Current.Shutdown();
                return;
            }

            LoadSettings();
            InitSystemTray();
            StartPipeServer();

            Loaded += (s, e) =>
            {
                CacheTemplateParts();
                ApplyLanguage();
                RegisterCustomHotkey();
                _ = CheckForUpdatesAsync(true);
            };
        }

        private void Window_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) DragMove();
        }

        private void CacheTemplateParts()
        {
            if (BtnToggleRed.Template != null)
                _txtMainBtn = BtnToggleRed.Template.FindName("TxtMainBtn", BtnToggleRed) as TextBlock;
        }

        // ═══════════════════════════════════════════════════════════════════
        // ČERVENÝ KURZOR – SetSystemCursor přístup
        //
        // SetSystemCursor(hcur, id) nahradí systémový kurzor s daným ID
        // za náš vlastní handle. Funguje GLOBÁLNĚ – ovlivní celý systém
        // včetně taskbaru, login screenu a všech aplikací. Žádné .cur soubory,
        // žádný registry klíč. Čistý WinAPI call.
        //
        // Obnovení: SystemParametersInfo(SPI_SETCURSORS, ...) resetuje
        // všechny kurzory zpět na hodnoty z registru (= výchozí téma).
        // ═══════════════════════════════════════════════════════════════════

        /// <summary>
        /// Vytvoří červený kurzor (šipka) jako GDI bitmap a vrátí jeho handle.
        /// Hotspot je vlevo nahoře (0,0) – stejně jako výchozí Windows šipka.
        /// </summary>
        private IntPtr CreateRedArrowCursor(int hotspotX = 0, int hotspotY = 0)
        {
            const int W = 32;
            const int H = 32;

            using var bmp = new Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(System.Drawing.Color.Transparent);

                // Nakreslíme klasický tvar šipky – vyplněný červeně, černý obrys
                var arrowPoints = new System.Drawing.Point[]
                {
                    new(0,  0),
                    new(0,  20),
                    new(5,  15),
                    new(9,  24),
                    new(12, 23),
                    new(8,  14),
                    new(14, 14)
                };

                using var fillBrush = new SolidBrush(System.Drawing.Color.Red);
                using var outline   = new System.Drawing.Pen(System.Drawing.Color.DarkRed, 1f);
                g.FillPolygon(fillBrush, arrowPoints);
                g.DrawPolygon(outline, arrowPoints);
            }

            // Převedeme Bitmap → HICON → ICONINFO → cursor handle
            IntPtr hIcon = bmp.GetHicon();
            try
            {
                GetIconInfo(hIcon, out ICONINFO ii);
                ii.fIcon    = false;        // false = kurzor (ne ikona)
                ii.xHotspot = hotspotX;
                ii.yHotspot = hotspotY;

                IntPtr hCursor = CreateIconIndirect(ref ii);

                // Uvolníme masky které GetIconInfo alokoval
                if (ii.hbmMask  != IntPtr.Zero) DeleteObject(ii.hbmMask);
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);

                return hCursor;
            }
            finally
            {
                DestroyIcon(hIcon);
            }
        }

        /// <summary>
        /// Nahradí VŠECHNY systémové kurzory červenou verzí.
        /// Středový kurzor (crosshair, text) má hotspot uprostřed.
        /// </summary>
        private void ApplyRedCursors()
        {
            try
            {
                foreach (uint id in SystemCursorIds)
                {
                    // Hotspot podle typu kurzoru
                    int hx = 0, hy = 0;
                    switch (id)
                    {
                        case 32515: // OCR_CROSS – křížek: hotspot uprostřed
                        case 32513: // OCR_IBEAM – text: hotspot uprostřed
                            hx = 16; hy = 16;
                            break;
                        case 32516: // OCR_UP – šipka nahoru: hotspot nahoře uprostřed
                            hx = 16; hy = 0;
                            break;
                    }

                    IntPtr hCursor = CreateRedArrowCursor(hx, hy);
                    if (hCursor != IntPtr.Zero)
                    {
                        // SetSystemCursor PŘEVEZME vlastnictví handle – nesmíme ho pak DestroyIcon
                        SetSystemCursor(hCursor, id);
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// Obnoví všechny systémové kurzory na výchozí téma z registru.
        /// </summary>
        private void RestoreSystemCursors()
        {
            try
            {
                // SPI_SETCURSORS = 0x0057 resetuje všechny kurzory z HKCU\Control Panel\Cursors
                SystemParametersInfo(SPI_SETCURSORS, 0, IntPtr.Zero, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            }
            catch { }
        }

        // ═══════════════════════════════════════════════════════════════════
        // CUSTOM ERROR OVERLAY
        // ═══════════════════════════════════════════════════════════════════
        private void ShowCustomError(string message, string title = null)
        {
            if (title == null) title = L("Error");
            ErrorTitle.Text   = title;
            ErrorMessage.Text = message;
            ErrorOverlay.Visibility = Visibility.Visible;
            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150));
            ErrorOverlay.BeginAnimation(OpacityProperty, fadeIn);
        }

        private void BtnErrorOk_Click(object sender, RoutedEventArgs e)
        {
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150));
            fadeOut.Completed += (s, a) => ErrorOverlay.Visibility = Visibility.Collapsed;
            ErrorOverlay.BeginAnimation(OpacityProperty, fadeOut);
        }

        // ═══════════════════════════════════════════════════════════════════
        // SYSTEM TRAY & NAMED PIPE
        // ═══════════════════════════════════════════════════════════════════
        private System.Drawing.Icon GetApplicationIcon()
        {
            try
            {
                string exePath = Process.GetCurrentProcess().MainModule.FileName;
                var icon = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (icon != null) return icon;
            }
            catch { }

            try
            {
                string icoPath = Path.Combine(
                    Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName), "icon.ico");
                if (File.Exists(icoPath)) return new System.Drawing.Icon(icoPath);
            }
            catch { }

            return SystemIcons.Application;
        }

        private void InitSystemTray()
        {
            _notifyIcon = new System.Windows.Forms.NotifyIcon
            {
                Icon    = GetApplicationIcon(),
                Visible = true,
                Text    = "RedVision"
            };
            _notifyIcon.DoubleClick += (s, e) => ShowWindow();

            var menu = new System.Windows.Forms.ContextMenuStrip();
            menu.Items.Add("Open RedVision", null, (s, e) => ShowWindow());
            menu.Items.Add("Exit",            null, (s, e) => ExitApplication());
            _notifyIcon.ContextMenuStrip = menu;
        }

        private void StartPipeServer()
        {
            _pipeServer = new NamedPipeServerStream(
                MutexName, PipeDirection.In, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            _pipeServer.BeginWaitForConnection(OnPipeConnection, null);
        }

        private void OnPipeConnection(IAsyncResult ar)
        {
            try
            {
                _pipeServer.EndWaitForConnection(ar);
                using var reader = new StreamReader(_pipeServer);
                if (reader.ReadToEnd() == "SHOW")
                    Dispatcher.Invoke(ShowWindow);
            }
            catch { }
            finally
            {
                _pipeServer.Dispose();
                StartPipeServer();
            }
        }

        private void ShowWindow()
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }

        // ═══════════════════════════════════════════════════════════════════
        // NASTAVENÍ
        // ═══════════════════════════════════════════════════════════════════
        private string GetConfigPath()
        {
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RedVision");
            Directory.CreateDirectory(folder);
            return Path.Combine(folder, "config.txt");
        }

        private void LoadSettings()
        {
            string path = GetConfigPath();
            if (!File.Exists(path)) return;

            try
            {
                foreach (var line in File.ReadAllLines(path))
                {
                    var parts = line.Split('=');
                    if (parts.Length != 2) continue;
                    switch (parts[0])
                    {
                        case "Language":    _language                  = parts[1]; break;
                        case "Ctrl":        ChkCtrl.IsChecked          = bool.Parse(parts[1]); break;
                        case "Alt":         ChkAlt.IsChecked           = bool.Parse(parts[1]); break;
                        case "Shift":       ChkShift.IsChecked         = bool.Parse(parts[1]); break;
                        case "Key":         TxtKey.Text                = parts[1]; break;
                        case "Startup":     ChkStartup.IsChecked       = bool.Parse(parts[1]); break;
                        case "Activations": _activationCount           = int.Parse(parts[1]); break;
                    }
                }
            }
            catch { }

            foreach (System.Windows.Controls.ComboBoxItem item in CmbLang.Items)
                if (item.Tag is string tag && tag == _language)
                {
                    CmbLang.SelectedItem = item;
                    break;
                }

            _isLoadingSettings = false;
            SaveSettings();
        }

        private void SaveSettings()
        {
            if (_isLoadingSettings) return;
            try
            {
                string path = GetConfigPath();
                string tmp  = path + ".tmp";
                File.WriteAllLines(tmp, new[]
                {
                    $"Language={_language}",
                    $"Ctrl={ChkCtrl.IsChecked}",
                    $"Alt={ChkAlt.IsChecked}",
                    $"Shift={ChkShift.IsChecked}",
                    $"Key={TxtKey.Text}",
                    $"Startup={ChkStartup.IsChecked}",
                    $"Activations={_activationCount}"
                });
                File.Replace(tmp, path, null);
            }
            catch { }
        }

        private void ChkStartup_Changed(object sender, RoutedEventArgs e)
        {
            ApplyStartupSetting();
            SaveSettings();
        }

        private void ApplyStartupSetting()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", true);
                if (ChkStartup.IsChecked == true)
                    key.SetValue("RedVision", Process.GetCurrentProcess().MainModule.FileName);
                else
                    key.DeleteValue("RedVision", false);
            }
            catch { }
        }

        // ═══════════════════════════════════════════════════════════════════
        // JAZYK & UI
        // ═══════════════════════════════════════════════════════════════════
        private void CmbLang_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CmbLang.SelectedItem is System.Windows.Controls.ComboBoxItem item && item.Tag is string tag)
            {
                _language = tag;
                ApplyLanguage();
                SaveSettings();
            }
        }

        private string L(string key)
        {
            if (Loc.TryGetValue(_language, out var dict) && dict.TryGetValue(key, out var val)) return val;
            if (Loc.TryGetValue("EN", out var en) && en.TryGetValue(key, out val)) return val;
            return key;
        }

        private void ApplyLanguage()
        {
            if (!IsInitialized) return;
            TxtTrayInfo.Text        = L("TrayInfo");
            BtnBack.Content         = L("Back");
            TxtSettingsTitle.Text   = L("Settings");
            TxtDisplayCategory.Text = L("Interface");
            TxtLangLabel.Text       = L("Language");
            ChkStartup.Content      = L("Startup");
            TxtHotkeyCategory.Text  = L("Hotkey");
            TxtKeyLabel.Text        = L("ActivationKey");
            TxtStats.Text           = string.Format(L("Stats"), _activationCount);
            UpdateToggleText(BtnToggleRed.IsChecked == true);
            SetUpdateButtonUI();
        }

        private void UpdateToggleText(bool isActive)
        {
            if (_txtMainBtn != null)
                _txtMainBtn.Text = isActive ? L("Deactivate") : L("Activate");
            TxtStatus.Text       = isActive ? L("RedOn") : L("RedOff");
            TxtStatus.Foreground = new SolidColorBrush(isActive
                ? WpfColor.FromRgb(255, 69, 58)
                : WpfColor.FromRgb(170, 170, 170));
        }

        private void SetUpdateButtonUI()
        {
            if (BtnUpdate == null) return;
            BtnUpdate.Content = $"⬇ {(_isUpdateAvailable ? L("Install") : L("UpToDate"))}";
            BtnUpdate.Background = new SolidColorBrush(_isUpdateAvailable
                ? WpfColor.FromRgb(48, 209, 88)
                : WpfColor.FromRgb(80, 80, 80));
        }

        // ═══════════════════════════════════════════════════════════════════
        // HOTKEY
        // ═══════════════════════════════════════════════════════════════════
        private void HotkeyChanged(object sender, RoutedEventArgs e) { RegisterCustomHotkey(); SaveSettings(); }
        private void TxtKey_TextChanged(object sender, TextChangedEventArgs e) { }

        private void TxtKey_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(TxtKey.Text))
            {
                TxtKey.Text = "R";
                ShowCustomError(L("EmptyKey"));
            }
            RegisterCustomHotkey();
            SaveSettings();
        }

        private void RegisterCustomHotkey()
        {
            if (_windowHandle == IntPtr.Zero) return;
            UnregisterHotKey(_windowHandle, HOTKEY_ID);

            uint modifiers = 0;
            if (ChkCtrl.IsChecked  == true) modifiers |= MOD_CONTROL;
            if (ChkAlt.IsChecked   == true) modifiers |= MOD_ALT;
            if (ChkShift.IsChecked == true) modifiers |= MOD_SHIFT;

            string keyText = TxtKey.Text?.Trim().ToUpper();
            if (string.IsNullOrEmpty(keyText)) return;

            if (Enum.TryParse(keyText, out Key parsedKey))
                RegisterHotKey(_windowHandle, HOTKEY_ID, modifiers,
                    (uint)KeyInterop.VirtualKeyFromKey(parsedKey));
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            _windowHandle = new WindowInteropHelper(this).Handle;
            _hwndSource   = HwndSource.FromHwnd(_windowHandle);
            _hwndSource.AddHook(HwndHook);
            RegisterCustomHotkey();
        }

        private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
            {
                BtnToggleRed.IsChecked = !BtnToggleRed.IsChecked;
                ApplyColorFilter();
                handled = true;
            }
            return IntPtr.Zero;
        }

        // ═══════════════════════════════════════════════════════════════════
        // BAREVNÝ FILTR + ČERVENÝ KURZOR
        // ═══════════════════════════════════════════════════════════════════
        private void BtnToggleRed_Click(object sender, RoutedEventArgs e) => ApplyColorFilter();

        private void ApplyColorFilter()
        {
            bool isActive = BtnToggleRed.IsChecked == true;

            MAGCOLORMATRIX matrix = isActive
                ? new MAGCOLORMATRIX { transform = (float[])_activeRedMatrix.transform.Clone() }
                : new MAGCOLORMATRIX { transform = (float[])IdentityMatrix.transform.Clone() };

            if (!MagSetFullscreenColorEffect(ref matrix))
            {
                ShowCustomError(L("ColorEffectFail"));
                BtnToggleRed.IsChecked = !isActive;
                return;
            }

            // ── Kurzor: zapnout/vypnout červenou verzi ────────────────────
            if (isActive)
                ApplyRedCursors();      // Nahradí všechny systémové kurzory červenými
            else
                RestoreSystemCursors(); // Obnoví výchozí kurzory z registru
            // ─────────────────────────────────────────────────────────────

            if (isActive)
            {
                _activationCount++;
                SaveSettings();
                TxtStats.Text = string.Format(L("Stats"), _activationCount);
            }

            StateDot.Fill = new SolidColorBrush(isActive
                ? WpfColor.FromRgb(48, 209, 88)
                : WpfColor.FromRgb(255, 69, 58));

            UpdateToggleText(isActive);
        }

        private void BtnSettings_Click(object sender, RoutedEventArgs e) => SwitchPanels(MainPanel, SettingsPanel);
        private void BtnBack_Click(object sender, RoutedEventArgs e)     => SwitchPanels(SettingsPanel, MainPanel);

        private void SwitchPanels(UIElement hidePanel, UIElement showPanel)
        {
            var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(150));
            fadeOut.Completed += (s, e) =>
            {
                hidePanel.Visibility = Visibility.Collapsed;
                showPanel.Visibility = Visibility.Visible;
                new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
                    .Let(a => showPanel.BeginAnimation(OpacityProperty, a));
            };
            hidePanel.BeginAnimation(OpacityProperty, fadeOut);
        }

        // ═══════════════════════════════════════════════════════════════════
        // GITHUB AKTUALIZACE
        // ═══════════════════════════════════════════════════════════════════
        private async Task CheckForUpdatesAsync(bool isAutomatic)
        {
            try
            {
                using var client = new HttpClient();
                client.DefaultRequestHeaders.UserAgent.ParseAdd("RedVision-Updater");
                client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github.v3+json");
                var response = await client.GetStringAsync(GitHubApiLatest);

                using var doc  = JsonDocument.Parse(response);
                var root       = doc.RootElement;
                string tag     = root.GetProperty("tag_name").GetString();
                _latestVersion = tag?.StartsWith("v") == true ? tag.Substring(1) : tag;

                if (Version.TryParse(_latestVersion, out Version online) &&
                    Version.TryParse("1.2.0",         out Version current) &&
                    online > current)
                {
                    _isUpdateAvailable = true;
                    if (root.TryGetProperty("assets", out JsonElement assets))
                        foreach (JsonElement asset in assets.EnumerateArray())
                        {
                            string name = asset.GetProperty("name").GetString();
                            if (name?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true)
                            {
                                _downloadUrl = asset.GetProperty("browser_download_url").GetString();
                                break;
                            }
                        }
                }
            }
            catch { }

            _isUpdateAvailable = _isUpdateAvailable && !string.IsNullOrEmpty(_downloadUrl);
            SetUpdateButtonUI();

            if (!isAutomatic)
                ShowCustomError(_isUpdateAvailable
                    ? string.Format(L("UpdateAvailable"), _latestVersion)
                    : L("Latest"));
        }

        private async void BtnUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (!_isUpdateAvailable)
            {
                BtnUpdate.IsEnabled = false;
                await CheckForUpdatesAsync(false);
                BtnUpdate.IsEnabled = true;
                return;
            }

            BtnUpdate.IsEnabled  = false;
            BtnUpdate.Content    = $"⏳ {L("Downloading")}";
            BtnUpdate.Background = new SolidColorBrush(WpfColor.FromRgb(255, 159, 10));

            try
            {
                using var client  = new HttpClient();
                var data          = await client.GetByteArrayAsync(_downloadUrl);
                string exePath    = Process.GetCurrentProcess().MainModule.FileName;
                string newFile    = exePath + ".new";
                File.WriteAllBytes(newFile, data);

                string bat = Path.Combine(Path.GetDirectoryName(exePath), "updater.bat");
                File.WriteAllText(bat,
                    $"@echo off\r\ntimeout /t 2 /nobreak > NUL\r\n" +
                    $"move /y \"{newFile}\" \"{exePath}\"\r\n" +
                    $"start \"\" \"{exePath}\"\r\ndel \"%~f0\"\r\n");
                Process.Start(new ProcessStartInfo
                    { FileName = bat, CreateNoWindow = true, UseShellExecute = false });
                ExitApplication();
            }
            catch (Exception ex)
            {
                ShowCustomError($"Update error: {ex.Message}");
                BtnUpdate.IsEnabled = true;
                SetUpdateButtonUI();
            }
        }

        // ═══════════════════════════════════════════════════════════════════
        // ZAVŘENÍ & UKONČENÍ
        // ═══════════════════════════════════════════════════════════════════
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_isExplicitClose) { e.Cancel = true; Hide(); }
            base.OnClosing(e);
        }

        private void ExitApplication()
        {
            _isExplicitClose = true;

            // Obnovit barvy
            var idMatrix = new MAGCOLORMATRIX { transform = (float[])IdentityMatrix.transform.Clone() };
            MagSetFullscreenColorEffect(ref idMatrix);
            MagUninitialize();

            // Obnovit kurzory
            RestoreSystemCursors();

            if (_windowHandle != IntPtr.Zero) UnregisterHotKey(_windowHandle, HOTKEY_ID);
            _notifyIcon?.Dispose();
            _pipeServer?.Dispose();
            _mutex?.Dispose();
            Close();
        }
    }

    // Pomocná extension aby šlo použít .Let() inline (nahrazuje lokální proměnné)
    internal static class Extensions
    {
        public static T Let<T>(this T self, Action<T> block) { block(self); return self; }
    }
}