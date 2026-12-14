using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace BlueGate;

internal sealed class Preferences
{
    public Dictionary<Guid, string> Aliases { get; set; } = new();
    public bool Dark { get; set; } = true;
    public bool Polish { get; set; } = true;
    private static string PathName => Path.Combine(PnpBackend.Root, "settings.json");
    public static Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PathName)) ?? new(); }
        catch { return new(); }
    }
    public void Save()
    {
        Directory.CreateDirectory(PnpBackend.Root);
        File.WriteAllText(PathName + ".tmp", JsonSerializer.Serialize(this));
        File.Move(PathName + ".tmp", PathName, true);
    }
}

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\BlueGate-" + WindowsIdentity.GetCurrent().User?.Value, out var first);
        if (!first)
        {
            MessageBox.Show("BlueGate is already running. Check the system tray.");
            return;
        }
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var window = new ManagerWindow();
            app.MainWindow = window;
            if (!args.Contains("--tray")) window.Show();
            app.Run();
        }
        catch (Exception ex) { MessageBox.Show(ex.ToString(), "BlueGate startup error"); }
    }
}

internal sealed class ManagerWindow : Window
{
    private readonly Preferences prefs = Preferences.Load();
    private readonly DockPanel root = new() { LastChildFill = true };
    private readonly StackPanel list = new();
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Forms.NotifyIcon tray;
    private System.Drawing.Icon? trayIcon;
    private bool lightTaskbar;
    private int trayIconSize;
    private bool trayDisposed;
    private readonly Forms.ContextMenuStrip trayMenu = new();
    private readonly DispatcherTimer timer;
    private List<AudioDevice> devices = new();
    private bool busy, quitting, editing;
    private Brush surface = Brushes.White, foreground = Brushes.Black, muted = Brushes.Gray;
    private string T(string pl, string en) => prefs.Polish ? pl : en;

    public ManagerWindow()
    {
        Title = "BlueGate 0.3.0";
        Width = 820;
        Height = 620;
        MinWidth = 530;
        MinHeight = 350;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI");
        Content = root;
        root.Margin = new Thickness(20);
        tray = new Forms.NotifyIcon { Text = "BlueGate", ContextMenuStrip = trayMenu };
        UpdateTrayGlyph();
        tray.Visible = true;
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left && !trayMenu.Visible)
            {
                trayMenu.Show(Forms.Cursor.Position);
            }
        };
        tray.DoubleClick += (_, _) => { trayMenu.Close(); ShowWindow(); };
        trayMenu.Opening += (_, _) => UpdateTray();
        Closing += (_, e) => { if (!quitting) { e.Cancel = true; Hide(); } };
        Closed += (_, _) => DisposeTray();
        Build();
        timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += async (_, _) =>
        {
            UpdateTrayGlyph();
            if (!busy && !editing && !trayMenu.Visible) await Refresh();
        };
        timer.Start();
        Loaded += async (_, _) => await Refresh();
        // Also populate tray when starting minimized.
        Dispatcher.BeginInvoke(new Action(async () => await Refresh()));
    }

    private void UpdateTrayGlyph()
    {
        if (trayDisposed) return;
        bool light = TrayGlyph.UsesLightTaskbar();
        int size = Math.Max(16, Forms.SystemInformation.SmallIconSize.Width);
        if (trayIcon is not null && lightTaskbar == light && trayIconSize == size) return;
        try
        {
            var next = TrayGlyph.Create(light, size);
            var old = trayIcon;
            tray.Icon = next;
            trayIcon = next;
            lightTaskbar = light;
            trayIconSize = size;
            old?.Dispose();

            // Native WPF title bar is light; keep its glyph dark.
            using var windowGlyph = TrayGlyph.Create(true, 32);
            var bitmap = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(
                windowGlyph.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            Icon = bitmap;
        }
        catch
        {
            if (trayIcon is null) tray.Icon = System.Drawing.SystemIcons.Application;
        }
    }

    private void DisposeTray()
    {
        if (trayDisposed) return;
        trayDisposed = true;
        tray.Visible = false;
        tray.Dispose();
        trayIcon?.Dispose();
        trayIcon = null;
    }

    private void Build()
    {
        Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(prefs.Dark ? "#17191F" : "#F2F4F7"));
        surface = new SolidColorBrush((Color)ColorConverter.ConvertFromString(prefs.Dark ? "#252933" : "#FFFFFF"));
        foreground = prefs.Dark ? Brushes.WhiteSmoke : new SolidColorBrush(Color.FromRgb(25, 30, 40));
        muted = prefs.Dark ? Brushes.LightGray : Brushes.DimGray;
        Foreground = foreground;
        if (list.Parent is ScrollViewer oldScroll) oldScroll.Content = null;
        if (status.Parent is Panel oldPanel) oldPanel.Children.Remove(status);
        root.Children.Clear();
        void Top(UIElement element) { DockPanel.SetDock(element, Dock.Top); root.Children.Add(element); }
        var header = new DockPanel { LastChildFill = true };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        DockPanel.SetDock(controls, Dock.Right);
        controls.Children.Add(Button(T("Odśwież", "Refresh"), async () => await Refresh()));
        controls.Children.Add(Button(prefs.Dark ? T("Jasny", "Light") : T("Ciemny", "Dark"), () => {
            prefs.Dark = !prefs.Dark; Save(); Build(); return Task.CompletedTask;
        }));
        controls.Children.Add(Button(prefs.Polish ? "EN" : "PL", () => {
            prefs.Polish = !prefs.Polish; Save(); Build(); return Task.CompletedTask;
        }));
        controls.Children.Add(Button(T("Autostart", "Startup"), () => { ConfigureStartup(); return Task.CompletedTask; }));
        header.Children.Add(controls);
        header.Children.Add(new TextBlock { Text = "BlueGate", FontSize = 29, FontWeight = FontWeights.SemiBold, Foreground = foreground });
        Top(header);
        Top(Label(T("Ręczne zarządzanie słuchawkami Bluetooth • Windows 11", "Manual Bluetooth audio control • Windows 11"), 14, muted));
        Top(Label(T("BlueGate włącza lub blokuje audio, nie rozłącza Bluetooth. Blokada pozostaje po zamknięciu programu.", "BlueGate enables or blocks audio, not the Bluetooth connection. Blocks persist after exit."), 12, muted));
        Top(new Separator { Margin = new Thickness(0, 10, 0, 8) });
        var scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        // Dock the status above a flexible list in a grid.
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(scroll, 0); body.Children.Add(scroll);
        Grid.SetRow(status, 1); body.Children.Add(status);
        root.Children.Add(body);
        status.Foreground = muted;
        Render();
    }

    private TextBlock Label(string text, double size, Brush? brush = null) =>
        new() { Text = text, FontSize = size, Foreground = brush ?? foreground, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };

    private Button Button(string text, Func<Task> action, bool enabled = true)
    {
        var b = new Button { Content = text, IsEnabled = enabled && !busy, Margin = new Thickness(3), Padding = new Thickness(10, 6, 10, 6), Cursor = System.Windows.Input.Cursors.Hand };
        b.Click += async (_, _) => { try { await action(); } catch (Exception ex) { ShowError(ex); } };
        return b;
    }

    private string Name(AudioDevice device) => prefs.Aliases.TryGetValue(device.Id, out var alias) && !string.IsNullOrWhiteSpace(alias) ? alias : device.Name;

    private void Render()
    {
        list.Children.Clear();
        if (devices.Count == 0) list.Children.Add(Label(T("Nie znaleziono obsługiwanych urządzeń Classic Bluetooth audio. Sparuj słuchawki i odśwież.", "No supported Classic Bluetooth audio profiles found. Pair a headset and refresh."), 14, muted));
        foreach (var device in devices)
        {
            var card = new Border { Background = surface, CornerRadius = new CornerRadius(10), Padding = new Thickness(14), Margin = new Thickness(0, 4, 0, 8) };
            var panel = new StackPanel();
            panel.Children.Add(Label(Name(device), 19));
            if (Name(device) != device.Name) panel.Children.Add(Label(device.Name, 12, muted));
            string state = AudioState(device);
            panel.Children.Add(Label(state + $"  |  {device.Disabled}/{device.Profiles} " + T("wyłączonych profili", "disabled profiles"), 13,
                device.HasRecovery ? (prefs.Dark ? Brushes.LightSkyBlue : Brushes.RoyalBlue) :
                device.AudioActive ? (prefs.Dark ? Brushes.LightGreen : Brushes.DarkGreen) : muted));
            var buttons = new WrapPanel();
            buttons.Children.Add(Button(AudioAction(device), () => Operate(device, device.HasRecovery ? "restore" : "block"), CanChange(device)));
            buttons.Children.Add(Button(T("Używaj tylko tego", "Use only this"), () => UseOnly(device), CanSelect(device)));
            buttons.Children.Add(Button(T("Zmień nazwę", "Rename"), () => { Rename(device); return Task.CompletedTask; }));
            panel.Children.Add(buttons);
            card.Child = panel;
            list.Children.Add(card);
        }
    }

    private string AudioState(AudioDevice device)
    {
        if (device.HasRecovery)
        {
            if (device.Profiles == 0) return T("Urządzenie niewykryte • zapis odzyskiwania", "Device not detected • recovery saved");
            if (device.Disabled == device.Profiles) return T("Audio zablokowane", "Audio blocked");
            return T("Blokada niepełna • przywróć profile", "Incomplete block • restore profiles");
        }
        if (device.Disabled > 0) return T("Profile wyłączone poza BlueGate", "Profiles disabled outside BlueGate");
        return device.AudioActive
            ? T("Audio dostępne • aktywny profil", "Audio available • active endpoint")
            : T("Audio dozwolone • brak aktywnego profilu", "Audio allowed • no active endpoint");
    }

    private string AudioAction(AudioDevice device) => device.HasRecovery
        ? T("Włącz audio", "Enable audio") : T("Zablokuj audio", "Block audio");

    private static bool CanChange(AudioDevice device) =>
        device.HasRecovery || (device.Profiles > device.Disabled && device.Profiles > 0);

    private static bool CanSelect(AudioDevice device) =>
        device.Profiles > 0 && (device.HasRecovery || device.Profiles > device.Disabled);

    private async Task UseOnly(AudioDevice device)
    {
        if (busy || editing) return;
        // Explicit confirmation: this also affects other supported Bluetooth microphones and speakers.
        var prompt = T(
            $"Włączyć audio dla {Name(device)} i zablokować wszystkie pozostałe obsługiwane urządzenia audio Bluetooth (w tym mikrofony i głośniki)?",
            $"Enable audio for {Name(device)} and block all other supported Bluetooth audio devices (including microphones and speakers)?");
        if (MessageBox.Show(prompt, "BlueGate", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await Operate(device, "only");
    }

    private async Task Refresh()
    {
        if (busy || editing) return;
        busy = true;
        try { devices = await Task.Run(PnpBackend.Devices); }
        catch (Exception ex) { ShowError(ex); }
        finally { busy = false; Render(); }
    }

    private async Task Operate(AudioDevice device, string operation)
    {
        if (busy || editing) return;
        busy = true;
        Render();
        status.Text = T("Wykonywanie operacji...", "Working...");
        try
        {
            string message = await Task.Run(() =>
            {
                if (operation == "only")
                {
                    PnpBackend.UseOnly(device.Id);
                    return T("Audio dozwolone tylko dla wybranego urządzenia Bluetooth. W razie potrzeby wybierz je w ustawieniach dźwięku.", "Audio allowed only for the selected Bluetooth device. Select it in Windows sound settings if needed.");
                }
                if (operation == "block")
                {
                    PnpBackend.Block(device.Id);
                    return T("Audio zablokowane. Połączenie Bluetooth może pozostać aktywne.", "Audio blocked. Bluetooth may remain connected.");
                }
                if (operation != "restore") throw new InvalidOperationException("Unsupported audio action.");
                PnpBackend.Restore(device.Id);
                return T("Audio włączone. Jeśli słuchawki nie są połączone, użyj ustawień Bluetooth Windows.", "Audio enabled. If the headset is not connected, use Windows Bluetooth settings.");
            });
            status.Text = message;
        }
        catch (Exception ex) { ShowError(ex); }
        finally { busy = false; await Refresh(); }
    }

    private void Rename(AudioDevice device)
    {
        editing = true;
        try
        {
            var input = new TextBox { Text = Name(device), Margin = new Thickness(12), MinWidth = 270 };
            var window = new Window { Title = T("Nazwa urządzenia", "Device name"), Owner = this, SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            var panel = new StackPanel();
            panel.Children.Add(input);
            var ok = new Button { Content = T("Zapisz", "Save"), IsDefault = true, Margin = new Thickness(12), Padding = new Thickness(8) };
            ok.Click += (_, _) => { window.DialogResult = true; };
            panel.Children.Add(ok); window.Content = panel;
            if (window.ShowDialog() == true)
            {
                var value = input.Text.Trim();
                if (value.Length == 0) prefs.Aliases.Remove(device.Id); else prefs.Aliases[device.Id] = value;
                Save(); Render();
            }
        }
        finally { editing = false; }
    }

    private void ConfigureStartup()
    {
        bool enabled = StartupTask.Exists();
        var prompt = enabled
            ? T("Wyłączyć uruchamianie BlueGate podczas logowania?", "Disable BlueGate at sign-in?")
            : T("Włączyć autostart z uprawnieniami administratora? Wymaga umieszczenia BlueGate.exe w chronionym katalogu Program Files.", "Start BlueGate with administrator permissions at sign-in? BlueGate.exe must be in a protected Program Files directory.");
        if (MessageBox.Show(prompt, "BlueGate", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        StartupTask.Set(!enabled);
        status.Text = enabled ? T("Autostart wyłączony.", "Startup disabled.") : T("Autostart włączony.", "Startup enabled.");
    }

    private void Save() { try { prefs.Save(); } catch (Exception ex) { ShowError(ex); } }
    private void ShowError(Exception ex) { status.Text = ex.Message; MessageBox.Show(ex.ToString(), "BlueGate", MessageBoxButton.OK, MessageBoxImage.Warning); }
    private void ShowWindow() { Show(); WindowState = WindowState.Normal; Activate(); }
    private void UpdateTray()
    {
        while (trayMenu.Items.Count > 0)
        {
            var old = trayMenu.Items[0];
            trayMenu.Items.RemoveAt(0);
            old.Dispose();
        }
        trayMenu.Items.Add(T("Otwórz BlueGate", "Open BlueGate"), null, (_, _) => ShowWindow());
        trayMenu.Items.Add(T("Odśwież urządzenia", "Refresh devices"), null, async (_, _) => await Refresh());
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        foreach (var device in devices)
        {
            var label = Name(device) + "  •  " + AudioAction(device);
            var item = new Forms.ToolStripMenuItem(label);
            item.Checked = !device.HasRecovery && device.AudioActive;
            item.ToolTipText = AudioState(device);
            item.Enabled = !busy && !editing && CanChange(device);
            item.Click += async (_, _) => await Operate(device, device.HasRecovery ? "restore" : "block");
            trayMenu.Items.Add(item);
        }
        var exclusive = new Forms.ToolStripMenuItem(T("Używaj tylko...", "Use only..."));
        foreach (var device in devices)
        {
            var option = new Forms.ToolStripMenuItem(Name(device));
            option.Enabled = !busy && !editing && CanSelect(device);
            option.Click += async (_, _) => await UseOnly(device);
            exclusive.DropDownItems.Add(option);
        }
        exclusive.Enabled = exclusive.DropDownItems.Count > 0 && !busy && !editing;
        trayMenu.Items.Add(exclusive);
        trayMenu.Items.Add(new Forms.ToolStripSeparator());
        trayMenu.Items.Add(T("Ustawienia Bluetooth Windows", "Windows Bluetooth settings"), null, (_, _) => Process.Start(new ProcessStartInfo("ms-settings:bluetooth") { UseShellExecute = true }));
        trayMenu.Items.Add(T("Zakończ (blokady pozostaną)", "Exit (blocks remain)"), null, (_, _) =>
        {
            if (busy) return;
            quitting = true; timer.Stop(); DisposeTray(); Application.Current.Shutdown();
        }).Enabled = !busy;
    }
}
