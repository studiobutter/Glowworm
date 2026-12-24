using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.AppLifecycle;
using Glowworm.Features.Database;
using Glowworm.Features.Screenshot;
using Glowworm.Features.Setting;
using Glowworm.Frameworks;
using Glowworm.Helpers;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Vanara.PInvoke;
using Windows.Graphics;


namespace Glowworm.Features.ViewHost;

[INotifyPropertyChanged]
public sealed partial class MainWindow : WindowEx
{


    public static new MainWindow Current { get; private set; }

    private const uint TrayCallbackMessage = (uint)User32.WindowMessage.WM_APP + 1u;
    private const int TrayMenuOpenId = 1001;
    private const int TrayMenuExitId = 1002;

    private readonly SystemBackdropHelper _backdropHelper;


    public MainWindow()
    {
        Current = this;
        MainWindowId = AppWindow.Id;
        _backdropHelper = new SystemBackdropHelper(this, SystemBackdropProperty.MicaAltDefault);
        this.InitializeComponent();
        InitializeMainWindow();
    }



    private void InitializeMainWindow()
    {
        Title = "Glowworm";
        AppWindow.TitleBar.ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.IconShowOptions = IconShowOptions.ShowIconAndSystemMenu;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.Closing += AppWindow_Closing;
        Content.KeyDown += Content_KeyDown;
        CenterInScreen(1200, 676);
        AdaptTitleBarButtonColorToActuallTheme();
        AppWindow.Changed += (s, e) =>
        {
            if (e.DidSizeChange)
            {
                UpdateTitleBarDragRectangles();
            }
        };
        UpdateTitleBarDragRectangles();
        SetIcon();
        WTSRegisterSessionNotification(WindowHandle, 0);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsResizable = false;
        }
        if (AppConfig.EnableTransparency)
        {
            _backdropHelper.TrySetMica(true);
        }
    }



    public override void CenterInScreen(int? width = null, int? height = null)
    {
        width = width <= 0 ? null : width;
        height = height <= 0 ? null : height;
        POINT point;
        GetCursorPos(out point);
        DisplayArea display = DisplayArea.GetFromPoint(new PointInt32(point.X, point.Y), DisplayAreaFallback.Nearest);

        // After a hibernation/resolution change the cursor position may be outside the new
        // monitor layout. Fall back to the primary display when the resolved area looks invalid.
        if (display.WorkArea.Width <= 0 || display.WorkArea.Height <= 0)
        {
            display = DisplayArea.Primary;
        }

        double scale = UIScale;
        // Guard against an unusable DPI value (e.g. window not yet fully initialised on resume).
        if (scale <= 0)
        {
            scale = 1.0;
        }
        int w = (int)((width * scale) ?? AppWindow.Size.Width);
        int h = (int)((height * scale) ?? AppWindow.Size.Height);
        int x = display.WorkArea.X + (display.WorkArea.Width - w) / 2;
        int y = display.WorkArea.Y + (display.WorkArea.Height - h) / 2;
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
    }



    public void UpdateTitleBarDragRectangles()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported() || AppWindow.TitleBar.ExtendsContentIntoTitleBar != true)
        {
            return;
        }

        try
        {
            double scale = UIScale;
            if (scale <= 0)
            {
                scale = 1.0;
            }

            int windowWidth = AppWindow.Size.Width;
            int titleBarHeight = (int)(48 * scale);

            // Determine tabs right edge in logical pixels:
            // Tabs start at 12px margin. Default fallback: 12 + 3 tabs * 200px + 12 buffer = 624
            double tabsLogicalRight = 624;
            if (MainContentHost?.FindName("GameTabs_Main") is GameTabs gameTabs &&
                gameTabs.TabsContainer is FrameworkElement tabsPanel &&
                tabsPanel.ActualWidth > 0)
            {
                tabsLogicalRight = tabsPanel.Margin.Left + tabsPanel.ActualWidth + 12;
            }

            // Determine right controls width in logical pixels:
            // 148px caption buttons + ~72px utility buttons + 8px buffer = 228
            double rightExcludedLogical = 228;
            if (MainContentHost?.FindName("GameTabs_Main") is GameTabs tabs &&
                tabs.RightControlsContainer is FrameworkElement rightPanel &&
                rightPanel.ActualWidth > 0)
            {
                rightExcludedLogical = rightPanel.ActualWidth + 148 + 8;
            }

            int dragStartX = (int)(tabsLogicalRight * scale);
            int dragEndX = windowWidth - (int)(rightExcludedLogical * scale);
            int dragWidth = dragEndX - dragStartX;

            var dragRects = new List<RectInt32>();
            if (dragWidth > 0)
            {
                dragRects.Add(new RectInt32(dragStartX, 0, dragWidth, titleBarHeight));
            }

            SetDragRectangles(dragRects.ToArray());
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"UpdateTitleBarDragRectangles failed: {ex.Message}");
        }
    }



    public override void Show()
    {
        try
        {
            // After hibernation/resume, monitor configuration (resolution, DPI) may have changed.
            // Always reposition to avoid stale size/position values computed at the old DPI.
            CenterInScreen(1200, 676);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CenterInScreen failed: {ex.Message}");
        }
        base.Show();
    }



    private void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (App.Current is App app && app.IsExiting)
        {
            return;
        }

        if (AppConfig.RunInSystemTray)
        {
            args.Cancel = true;
            Hide();
        }
        else
        {
            App.Current.Exit();
        }
    }



    private void Content_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        // Removed Escape key closing the app
#if DEBUG
        if (e.Key == Windows.System.VirtualKey.F12)
        {
            _ = ScreenCaptureService.CaptureAppWindowAsync(WindowHandle);
        }
#endif
    }



    private DateTimeOffset _lastActivatedTime = DateTimeOffset.Now;


    protected override nint WindowSubclassProc(HWND hWnd, uint uMsg, nint wParam, nint lParam, nuint uIdSubclass, nint dwRefData)
    {
        if (uMsg == (uint)User32.WindowMessage.WM_QUERYENDSESSION)
        {
            return 1;
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_ENDSESSION)
        {
            if (wParam != IntPtr.Zero && App.Current is App app)
            {
                app.Exit();
            }
            return IntPtr.Zero;
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_ACTIVATE || uMsg == (uint)User32.WindowMessage.WM_POINTERACTIVATE)
        {
            // ????
            if (wParam is 0x1 or 0x2)
            {
                // WA_ACTIVE or WA_CLICKACTIVE
                var now = DateTimeOffset.Now;
                WeakReferenceMessenger.Default.Send(new MainWindowStateChangedMessage
                {
                    Activate = true,
                    CurrentTime = now,
                    LastActivatedTime = _lastActivatedTime,
                });
                _lastActivatedTime = now;
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_SYSCOMMAND)
        {
            if (wParam == 0xF030)
            {
                // SC_MAXIMIZE
                // ?????????????,WinAppSDK ????? Bug
                return IntPtr.Zero;
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_WTSSESSION_CHANGE)
        {
            if (wParam == 0x7)
            {
                // WTS_SESSION_LOCK
                // ??,??????
                WeakReferenceMessenger.Default.Send(new MainWindowStateChangedMessage { SessionLock = true, CurrentTime = DateTimeOffset.Now });
            }
            else if (wParam == 0x8)
            {
                // WTS_SESSION_UNLOCK 
                SetIcon();
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_POWERBROADCAST)
        {
            if (wParam == 0x0007 || wParam == 0x0012)
            {
                // PBT_APMRESUMESUSPEND or PBT_APMRESUMEAUTOMATIC
                SetIcon();
            }
        }
        else if (uMsg == 0x02E0) // WM_DPICHANGED
        {
            // Update drag rect to match new DPI so the title bar remains draggable.
            // UIScale re-reads GetDpiForWindow which is already updated at this point.
            try
            {
                UpdateTitleBarDragRectangles();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"WM_DPICHANGED drag rect update failed: {ex.Message}");
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_DEVICECHANGE)
        {
            // ??????/??
            if (wParam == 0x8000)
            {
                // DBT_DEVICEARRIVAL
                User32.DEV_BROADCAST_HDR dev = Marshal.PtrToStructure<User32.DEV_BROADCAST_HDR>(lParam);
                if (dev.dbch_devicetype is User32.DBT_DEVTYPE.DBT_DEVTYP_VOLUME)
                {
                    // WeakReferenceMessenger.Default.Send(new RemovableStorageDeviceChangedMessage());
                }
            }
            else if (wParam == 0x8004)
            {
                // DBT_DEVICEREMOVECOMPLETE
                User32.DEV_BROADCAST_HDR dev = Marshal.PtrToStructure<User32.DEV_BROADCAST_HDR>(lParam);
                if (dev.dbch_devicetype is User32.DBT_DEVTYPE.DBT_DEVTYP_VOLUME)
                {
                    // WeakReferenceMessenger.Default.Send(new RemovableStorageDeviceChangedMessage());
                }
            }
        }
        else if (uMsg == TrayCallbackMessage)
        {
            // Shell may send different mouse messages for tray interactions depending on OS.
            int msg = (int)lParam & 0xFFFF;
            if (msg == (int)User32.WindowMessage.WM_LBUTTONDBLCLK || msg == (int)User32.WindowMessage.WM_LBUTTONUP)
            {
                App.Current.EnsureMainWindow();
                return IntPtr.Zero;
            }
            if (msg == (int)User32.WindowMessage.WM_RBUTTONUP || msg == (int)User32.WindowMessage.WM_CONTEXTMENU)
            {
                try
                {
                    ShowTrayContextMenu();
                }
                catch { }
                return IntPtr.Zero;
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_COMMAND)
        {
            int commandId = (int)wParam & 0xFFFF;
            if (commandId == TrayMenuOpenId)
            {
                App.Current.EnsureMainWindow();
                return IntPtr.Zero;
            }
            if (commandId == TrayMenuExitId)
            {
                App.Current.Exit();
                return IntPtr.Zero;
            }
        }
        else if (uMsg == (uint)User32.WindowMessage.WM_HOTKEY)
        {
            if (wParam == 44444)
            {
                this.Show();
            }
            else if (wParam == 44445)
            {
                // ??
                ScreenCaptureService.Capture();
            }
        }
        // "TaskbarCreated" is broadcast by the shell whenever Explorer (re)starts.
        // We must re-add the tray icon because Explorer wipes all notification area icons on crash.
        else if (uMsg != 0 && App.Current is App app && uMsg == app.TaskbarCreatedMessage)
        {
            app.RespawnTrayIcon();
        }
        return base.WindowSubclassProc(hWnd, uMsg, wParam, lParam, uIdSubclass, dwRefData);
    }

    private void ShowTrayContextMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            AppendMenu(menu, MF_STRING, new UIntPtr(TrayMenuOpenId), "Open");
            AppendMenu(menu, MF_STRING, new UIntPtr(TrayMenuExitId), "Exit");
            POINT point;
            GetCursorPos(out point);
            SetForegroundWindow(WindowHandle);
            int commandId = TrackPopupMenuEx(menu, TPM_LEFTALIGN | TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, point.X, point.Y, WindowHandle, IntPtr.Zero);
            if (commandId == TrayMenuOpenId)
            {
                App.Current.EnsureMainWindow();
            }
            else if (commandId == TrayMenuExitId)
            {
                App.Current.Exit();
            }
            PostMessage(WindowHandle, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }



    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string lpNewItem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    private const uint MF_STRING = 0x00000000;
    private const uint TPM_LEFTALIGN = 0x00000000;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint WM_NULL = 0x0000;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int TrackPopupMenuEx(IntPtr hMenu, uint uFlags, int x, int y, IntPtr hWnd, IntPtr lptpm);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSRegisterSessionNotification(IntPtr hWnd, int dwFlags);


    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSUnRegisterSessionNotification(IntPtr hWnd);

}
