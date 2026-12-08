// Uno hosting entry point for Reactor.
//
// Replaces the Windows framework's src/Reactor/Hosting/ReactorApp.cs (which is
// built on Application.Start + Win32/DWM/shell P/Invoke). Here, startup goes
// through Uno's UnoPlatformHostBuilder (Uno 6 unified Skia hosting) and a
// code-only Application subclass. Only the static surface the shared core reads
// (ActiveHostInternal, UIDispatcher, …) plus the public Run/OpenWindow entry points
// are provided. Multi-window is real on the desktop heads (every window gets its own
// ReactorHost); tray icons and window persistence remain stubs.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hosting;
using Microsoft.UI.Windowing;

namespace Microsoft.UI.Reactor;

/// <summary>Startup configuration captured before the Uno host bootstraps.</summary>
internal sealed record ReactorAppOptions(
    Func<Component>? RootFactory = null,
    Func<RenderContext, Element>? RootRenderFunc = null,
    Action<ReactorHost>? Configure = null,
    string WindowTitle = "Reactor App",
    double? WindowWidth = null,
    double? WindowHeight = null,
    bool FullScreen = false,
    // A type from the app's own assembly, for the Dev Server client (DevServerConnection).
    Type? AppType = null);

/// <summary>
/// Application entry point for Reactor apps running on Uno Platform Skia targets
/// (desktop + WebAssembly, and theoretically mobile).
/// </summary>
public static partial class ReactorApp
{
    private static ReactorAppOptions _options = new();
    internal static ReactorAppOptions Options
    {
        get => Volatile.Read(ref _options);
        set => Volatile.Write(ref _options, value);
    }

    private static ReactorHost? _activeHost;

    /// <summary>The host of the active Reactor window (single-window model).</summary>
    public static ReactorHost? ActiveHost => Volatile.Read(ref _activeHost);

    internal static ReactorHost? ActiveHostInternal
    {
        get => Volatile.Read(ref _activeHost);
        set => Volatile.Write(ref _activeHost, value);
    }

    private static DispatcherQueue? _uiDispatcher;

    /// <summary>The UI dispatcher captured at launch (null before the window exists).</summary>
    public static DispatcherQueue? UIDispatcher
    {
        get => Volatile.Read(ref _uiDispatcher);
        internal set => Volatile.Write(ref _uiDispatcher, value);
    }

    /// <summary>
    /// Replaces the desktop platform providers (X11, FrameBuffer, macOS, Win32) with a custom
    /// host, e.g. Uno's UWP CoreWindow host for Xbox. Receives the builder with the app already
    /// set and returns the one to build. Only read by the desktop head; set it before <c>Run</c>.
    /// </summary>
    public static Func<Uno.UI.Hosting.IUnoPlatformHostBuilder, Uno.UI.Hosting.IUnoPlatformHostBuilder>? HostBuilderOverride { get; set; }

    /// <summary>Optional process-wide logger snapshotted by each host at construction.</summary>
    public static ILogger? AppLogger { get; set; }

    /// <summary>
    /// Optional process-wide unhandled-exception hook. Return true to mark the
    /// exception handled; return false (or leave null) to let it crash. Mirrors
    /// the Windows framework's <c>ReactorApp.OnUnhandledException</c>.
    /// </summary>
    public static Func<Exception, bool>? OnUnhandledException { get; set; }

    private static RenderErrorHandler? _defaultRenderErrorHandler;

    /// <summary>
    /// App-wide replacement for the built-in render-error fallback, which shows the full
    /// exception text (type, message, stack trace). <c>null</c> (the default) keeps the
    /// built-in fallback. Read by the shared reconciler at error time; mirrors the
    /// Windows framework's property. (issue #1291)
    /// </summary>
    public static RenderErrorHandler? DefaultRenderErrorHandler
    {
        get => Volatile.Read(ref _defaultRenderErrorHandler);
        set => Volatile.Write(ref _defaultRenderErrorHandler, value);
    }

    /// <summary>Devtools are not available in the Uno port.</summary>
    public static bool DevtoolsEnabled => false;

    // ── window topology (tray icons remain a Windows-shell stub) ──
    private static readonly List<ReactorWindow> _windows = new();
    private static readonly List<ReactorTrayIcon> _trayIcons = new();

    /// <summary>Snapshot of open Reactor windows.</summary>
    public static IReadOnlyList<ReactorWindow> Windows
    {
        get { lock (_windows) { return _windows.ToArray(); } }
    }

    /// <summary>The primary (first) window, or null before launch.</summary>
    public static ReactorWindow? PrimaryWindow { get; internal set; }

    internal static void RegisterWindow(ReactorWindow w)
    {
        lock (_windows) { if (!_windows.Contains(w)) _windows.Add(w); }
        PrimaryWindow ??= w;
    }

    internal static void UnregisterWindow(ReactorWindow w)
    {
        lock (_windows)
        {
            _windows.Remove(w);
            if (ReferenceEquals(PrimaryWindow, w))
                PrimaryWindow = _windows.Count > 0 ? _windows[0] : null;
        }
    }

    /// <summary>Finds an open window by its <see cref="WindowSpec.Key"/>.</summary>
    public static ReactorWindow? FindWindow(WindowKey key)
    {
        lock (_windows)
        {
            foreach (var w in _windows)
                if (w.Spec.Key == key) return w;
        }
        return null;
    }

    /// <summary>
    /// The open Reactor window whose content <paramref name="root"/> belongs to, or <c>null</c>.
    /// Windows matches the hosting <c>AppWindow</c> id; on Uno each window has its own
    /// <see cref="XamlRoot"/>, so the root itself identifies the window.
    /// </summary>
    internal static ReactorWindow? FindWindowForXamlRoot(XamlRoot? root)
    {
        if (root is null) return null;
        foreach (var w in Windows)
        {
            if (!w.IsClosingOrDisposed && ReferenceEquals(w.NativeWindow.Content?.XamlRoot, root)) return w;
        }
        return null;
    }

    /// <summary>
    /// Opens a window hosting its own Reactor tree. Signature-compatible with the
    /// Windows framework's <c>ReactorApp.OpenWindow</c>.
    /// </summary>
    /// <remarks>
    /// <para>Real secondary windows work on every Uno <b>desktop</b> head
    /// (X11 / Win32 / macOS / FrameBuffer). Android and iOS do not support secondary
    /// windows: Uno throws <see cref="InvalidOperationException"/> from the
    /// <c>Window</c> constructor, which <c>UseOpenWindow</c> catches and degrades to
    /// a null handle rather than failing the render.</para>
    /// <para>Must be called on the UI thread.</para>
    /// </remarks>
    public static ReactorWindow OpenWindow(
        WindowSpec spec,
        Func<Component> root,
        Action<ReactorHost>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(root);
        return OpenWindowCore(spec, root, renderFunc: null, configure);
    }

    /// <summary>
    /// Opens a window with a render-function root. See the <see cref="Component"/>
    /// overload for platform support and <paramref name="configure"/> semantics.
    /// </summary>
    public static ReactorWindow OpenWindow(
        WindowSpec spec,
        Func<RenderContext, Element> render,
        Action<ReactorHost>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(render);
        return OpenWindowCore(spec, rootFactory: null, render, configure);
    }

    // Single construction path for every Reactor window — the primary one that
    // UnoBootstrap opens at launch and every secondary window opened later.
    internal static ReactorWindow OpenWindowCore(
        WindowSpec spec,
        Func<Component>? rootFactory,
        Func<RenderContext, Element>? renderFunc,
        Action<ReactorHost>? configure)
    {
        // On Android/iOS this throws InvalidOperationException for anything after
        // the first window. Deliberately not caught here: UseOpenWindow handles it.
        var native = new Microsoft.UI.Xaml.Window();
        var window = new ReactorWindow(native, spec);
        var host = new ReactorHost(native) { OwningWindow = window };
        window.Host = host;

        configure?.Invoke(host);
        RegisterWindow(window);
        native.Closed += (_, _) => UnregisterWindow(window);

        try
        {
            if (rootFactory is not null)
                host.Mount(rootFactory());
            else if (renderFunc is not null)
                host.Mount(renderFunc);

            ApplyChrome(native, spec);
            native.Activate();
            // DIP->physical sizing needs a live RasterizationScale, so it can
            // only run once the window has a XamlRoot. Attempt it here and let
            // ReactorWindow.OnContentAttached retry if that hasn't happened yet.
            window.ApplyInitialSize();
        }
        catch
        {
            UnregisterWindow(window);
            try { host.Dispose(); } catch { /* best effort */ }
            throw;
        }

        return window;
    }

    // Title + caption height. AppWindow is only partially supported across Skia
    // heads, so every step is best-effort.
    private static void ApplyChrome(Microsoft.UI.Xaml.Window native, WindowSpec spec)
    {
        try { native.Title = spec.Title; } catch { /* best effort */ }

        if (spec.TitleBarHeight is { } height)
        {
            try
            {
                var titleBar = native.AppWindow?.TitleBar;
                if (titleBar is not null)
                {
                    titleBar.PreferredHeightOption = height switch
                    {
                        WindowTitleBarHeight.Tall => TitleBarHeightOption.Tall,
                        WindowTitleBarHeight.Collapsed => TitleBarHeightOption.Collapsed,
                        _ => TitleBarHeightOption.Standard,
                    };
                }
            }
            catch { /* caption sizing unsupported on this head */ }
        }
    }

    /// <summary>Tray icons are a Windows shell feature; returns a stub handle.</summary>
    public static ReactorTrayIcon OpenTrayIcon(TrayIconSpec spec)
    {
        var icon = new ReactorTrayIcon(spec);
        lock (_trayIcons) { _trayIcons.Add(icon); }
        return icon;
    }

    /// <summary>Finds a registered tray-icon stub by key.</summary>
    public static ReactorTrayIcon? FindTrayIcon(WindowKey key)
    {
        lock (_trayIcons)
        {
            foreach (var t in _trayIcons)
                if (t.Spec.Key == key) return t;
        }
        return null;
    }

    /// <summary>
    /// Bulk-registers the built-in control catalog. Factory methods already
    /// self-register on first use, so this is only needed for the direct
    /// element-record idiom. The Uno port relies on factory self-registration,
    /// so this is currently a no-op kept for API parity.
    /// </summary>
    public static void RegisterAllBuiltIns() { /* factories self-register */ }

    // ── public Run entry points ───────────────────────────────────────────

    /// <summary>
    /// Launches a Reactor app whose root is a <see cref="Component"/> subclass.
    /// Blocks until the window closes (desktop, iOS). On WebAssembly, where the
    /// browser thread can't block, it starts the app and returns, so code after
    /// the call runs right away there. On Android it only records the root and
    /// returns: the Application Reactor adds runs <c>Main</c> and then starts the app.
    /// </summary>
    public static void Run<TRoot>(
        string title = "Reactor App",
        double? width = null,
        double? height = null,
        bool fullScreen = false,
        Action<ReactorHost>? configure = null)
        where TRoot : Component, new()
    {
        Options = new ReactorAppOptions(
            RootFactory: static () => new TRoot(),
            AppType: typeof(TRoot),
            Configure: configure,
            WindowTitle: title,
            WindowWidth: width,
            WindowHeight: height,
            FullScreen: fullScreen);
        UnoBootstrap.Run();
    }

    /// <summary>
    /// Launches a Reactor app from a render function (no Component subclass).
    /// Blocks until the window closes (desktop, iOS); returns once the app has
    /// started on WebAssembly, and right away on Android. See <see cref="Run{TRoot}"/>.
    /// </summary>
    public static void Run(
        string title,
        Func<RenderContext, Element> rootRender,
        double? width = null,
        double? height = null,
        bool fullScreen = false,
        Action<ReactorHost>? configure = null)
    {
        Options = new ReactorAppOptions(
            RootRenderFunc: rootRender,
            AppType: rootRender.Method.DeclaringType,
            Configure: configure,
            WindowTitle: title,
            WindowWidth: width,
            WindowHeight: height,
            FullScreen: fullScreen);
        UnoBootstrap.Run();
    }

    /// <summary>
    /// Async mirror of <see cref="Run{TRoot}"/>, for callers that want the host's
    /// <see cref="Task"/>. <see cref="Run{TRoot}"/> already works on WebAssembly,
    /// so this is not required there. On WebAssembly the task never completes,
    /// since the browser app keeps running until the page is closed.
    /// </summary>
    public static Task RunAsync<TRoot>(
        string title = "Reactor App",
        double? width = null,
        double? height = null,
        bool fullScreen = false,
        Action<ReactorHost>? configure = null)
        where TRoot : Component, new()
    {
        Options = new ReactorAppOptions(
            RootFactory: static () => new TRoot(),
            AppType: typeof(TRoot),
            Configure: configure,
            WindowTitle: title,
            WindowWidth: width,
            WindowHeight: height,
            FullScreen: fullScreen);
        return UnoBootstrap.RunAsync();
    }

    /// <summary>Async mirror of the render-function <see cref="Run(string, Func{RenderContext, Element}, double?, double?, bool, Action{ReactorHost}?)"/>.</summary>
    public static Task RunAsync(
        string title,
        Func<RenderContext, Element> rootRender,
        double? width = null,
        double? height = null,
        bool fullScreen = false,
        Action<ReactorHost>? configure = null)
    {
        Options = new ReactorAppOptions(
            RootRenderFunc: rootRender,
            AppType: rootRender.Method.DeclaringType,
            Configure: configure,
            WindowTitle: title,
            WindowWidth: width,
            WindowHeight: height,
            FullScreen: fullScreen);
        return UnoBootstrap.RunAsync();
    }

    // ── Android entry point ───────────────────────────────────────────────

    /// <summary>
    /// Builds the Uno host that runs <typeparamref name="TRoot"/>, without running it.
    /// </summary>
    /// <remarks>
    /// <para>Not needed by default: Android does not start from <c>Main</c>, but the
    /// Application Reactor adds runs it, so <see cref="Run{TRoot}"/> works there too.
    /// This is for an app that sets <c>ReactorAndroidEntry</c> to <c>false</c> to keep
    /// its own <c>NativeApplication</c>; Uno runs the host its <c>CreateHost</c>
    /// override returns:</para>
    /// <code>
    /// public class Application : Uno.UI.Runtime.Android.NativeApplication
    /// {
    ///     public Application(IntPtr javaReference, JniHandleOwnership transfer)
    ///         : base(javaReference, transfer) { }
    ///
    ///     protected override UnoPlatformHost CreateHost() =&gt;
    ///         ReactorApp.CreateHost&lt;CounterApp&gt;("My App");
    /// }
    /// </code>
    /// <para>Everything above the hosting layer — components, hooks, the
    /// reconciler — is identical to desktop and WebAssembly. The Apple heads start
    /// from a real <c>Main</c> and use <see cref="Run{TRoot}"/>.</para>
    /// </remarks>
    public static Uno.UI.Hosting.UnoPlatformHost CreateHost<TRoot>(
        string title = "Reactor App",
        Action<ReactorHost>? configure = null)
        where TRoot : Component, new()
    {
        Options = new ReactorAppOptions(
            RootFactory: static () => new TRoot(),
            AppType: typeof(TRoot),
            Configure: configure,
            WindowTitle: title);
        return UnoBootstrap.BuildHost();
    }

    /// <summary>
    /// Render-function overload of <see cref="CreateHost{TRoot}"/> for the Android head.
    /// </summary>
    public static Uno.UI.Hosting.UnoPlatformHost CreateHost(
        string title,
        Func<RenderContext, Element> rootRender,
        Action<ReactorHost>? configure = null)
    {
        Options = new ReactorAppOptions(
            RootRenderFunc: rootRender,
            AppType: rootRender.Method.DeclaringType,
            Configure: configure,
            WindowTitle: title);
        return UnoBootstrap.BuildHost();
    }
}
