// Uno host-builder bootstrap + code-only Application subclass.
//
// Uno hosts every head behind UnoPlatformHostBuilder (Uno.UI.Hosting). Each
// platform provider's Use*() extension lives in a runtime package that only its
// own TFM references, so the providers are picked per-TFM: wasm gets
// UseWebAssembly(), iOS UseAppleUIKit(), Android UseAndroid(), and desktop the
// X11/Framebuffer/macOS/Win32 providers (the builder picks the one available at
// runtime).

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Reactor.Hosting;
using Uno.UI.Hosting;

namespace Microsoft.UI.Reactor;

internal static class UnoBootstrap
{
    public static void Run()
    {
#if __WASM__
        // The browser thread can't block, so Uno's host.Run() throws on WebAssembly.
        // Start the host and return instead: Uno.Wasm.Bootstrap calls Main through
        // runMain, which keeps the runtime alive after Main returns, and the host's
        // run loop never completes. Nobody awaits the task, so report its faults here
        // or they are lost.
        RunAsync().ContinueWith(
            static t => { ReportStartupFailure(t.Exception!.GetBaseException()); },
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
#elif __ANDROID__
        // Android never calls Main on its own. When it runs, ReactorAndroidApplication
        // invoked it to read the options ReactorApp.Run just recorded, and builds and
        // runs the host itself once Main returns.
#else
        BuildHost().Run();
#endif
    }

    public static Task RunAsync() => BuildHost().RunAsync();

    /// <summary>
    /// Offers a failed start to <see cref="ReactorApp.OnUnhandledException"/>. If the app
    /// doesn't handle it, prints it and, outside the browser, ends the app.
    /// </summary>
    /// <returns>Whether the app handled it.</returns>
    internal static bool ReportStartupFailure(Exception ex)
    {
        // A render error the app propagated (RenderError.Propagate) was already offered
        // to OnUnhandledException, which declined it; don't ask twice.
        if (!Microsoft.UI.Reactor.Core.RenderErrorDispatch.TryConsumeDeclined(ex) && ReactorApplication.ReportUnhandled(ex))
            return true;

        Console.Error.WriteLine($"Reactor app failed to start: {ex}");
#if !__WASM__
        // What a crash would have done; a rethrow could be swallowed by the head again.
        EndFailedLaunch(exitCode: 1);
#endif
        return false;
    }

#if !__WASM__
    internal static void EndFailedLaunch(int exitCode)
    {
#if __ANDROID__
        // Ending the process isn't an exit on Android: the system restarts the activity
        // it left on top, which fails to launch again, about once a second. Closing the
        // app's tasks ends it instead.
        var activityManager = (global::Android.App.ActivityManager?)global::Android.App.Application.Context
            .GetSystemService(global::Android.Content.Context.ActivityService);
        foreach (var task in activityManager?.AppTasks ?? [])
            task.FinishAndRemoveTask();
#else
        Environment.Exit(exitCode);
#endif
    }
#endif

    internal static UnoPlatformHost BuildHost()
    {
        var builder = UnoPlatformHostBuilder.Create()
            .App(() => new ReactorApplication());

#if __WASM__
        builder = builder.UseWebAssembly();
#elif __IOS__
        // Apple heads DO start from a real Main, and Uno gives them the same
        // host-builder shape as desktop — so ReactorApp.Run works there
        // unchanged, with UIKit as the platform provider. Only net10.0-ios is
        // targeted: Mac Catalyst (which also defines __IOS__) and tvOS are out of
        // scope, but would take this same provider, so enabling either is a TFM
        // and package reference, plus __TVOS__ here for tvOS.
        builder = builder.UseAppleUIKit();
#elif __ANDROID__
        // Android has no console entry point: the OS instantiates the head's
        // Application — ReactorAndroidApplication, which runs Main (ReactorAndroidEntry),
        // or the app's own NativeApplication, whose CreateHost calls ReactorApp.CreateHost —
        // and Uno runs the host it returns.
        builder = builder.UseAndroid();
#else
        builder = ReactorApp.HostBuilderOverride?.Invoke(builder) ?? UseDesktopProviders(builder);
#endif

        return builder.Build();
    }

#if !__WASM__ && !__IOS__ && !__ANDROID__
    // Apart from BuildHost so a custom host doesn't need the desktop provider assemblies to be present when it is jitted.
    [global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static IUnoPlatformHostBuilder UseDesktopProviders(IUnoPlatformHostBuilder builder) => builder
        .UseX11()
        .UseLinuxFrameBuffer()
        .UseMacOS()
        .UseWin32();
#endif
}

/// <summary>
/// The Uno <see cref="Application"/> that hosts a Reactor tree. Created by
/// <see cref="UnoBootstrap"/>; reads startup config from <see cref="ReactorApp.Options"/>.
/// </summary>
internal sealed class ReactorApplication : Application
{
    private ReactorWindow? _primary;

    // Where a XAML app's generated InitializeComponent connects to the Dev Server.
    public ReactorApplication() => DevServerConnection.TryConnect(ReactorApp.Options.AppType);

    /// <summary>
    /// The shared unhandled-exception path: logs through <see cref="ReactorApp.AppLogger"/>
    /// and asks <see cref="ReactorApp.OnUnhandledException"/>. Also used by the shared
    /// <c>RenderErrorDispatch</c> for render errors routed here by
    /// <c>RenderError.Propagate</c>. Mirrors the Windows framework.
    /// </summary>
    internal static bool ReportUnhandled(Exception ex) => ReportUnhandled(ex, ReactorApp.OnUnhandledException);

    private static bool ReportUnhandled(Exception ex, Func<Exception, bool>? callback)
    {
        ReactorApp.AppLogger?.LogError(ex, "UnhandledException: {ExceptionType}: {ExceptionMessage}", ex.GetType().Name, ex.Message);
        return callback is not null && callback(ex);
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Uno's heads don't agree on what an exception escaping OnLaunched does. On
        // WebAssembly and Win32 Uno calls it from a dispatched callback whose catch only
        // writes to Uno's own logger, which a Reactor app doesn't configure: a throwing
        // `configure` left a blank page, or a process running with no window, and printed
        // nothing. Report it here instead, the same way on every head.
        try
        {
            // One dispatch for the whole launch: a render error the app declined during
            // the first mount keeps its mark until the catch below, instead of losing it
            // when the failed window's host is disposed.
            using (Microsoft.UI.Reactor.Core.RenderErrorDispatch.EnterPropagationScope())
                Launch();
        }
        catch (Exception ex)
        {
            bool handled = UnoBootstrap.ReportStartupFailure(ex);
#if !__WASM__
            // Like the Windows host's ExitIfStartupOpenedNoSurface: a handled failure that
            // left no window doesn't keep a process running with nothing on screen.
            if (handled && ReactorApp.Windows.Count == 0)
                UnoBootstrap.EndFailedLaunch(exitCode: 0);
#endif
        }
    }

    private void Launch()
    {
        // Process-wide unhandled-exception routing. Mirrors the Windows host:
        // log, then let an app-supplied hook decide whether to swallow. Unknown
        // exceptions are left unhandled so the app crashes with a useful error
        // rather than limping along corrupt.
        UnhandledException += (_, e) =>
        {
            // A render error the app asked to propagate (RenderError.Propagate) was already
            // offered to OnUnhandledException, which declined it; don't ask twice.
            if (Microsoft.UI.Reactor.Core.RenderErrorDispatch.TryConsumeDeclined(e.Exception))
                return;
            // Read the callback once: a one-shot callback that unregisters itself before
            // returning true must still have its decision applied.
            var callback = ReactorApp.OnUnhandledException;
            bool handled = ReportUnhandled(e.Exception, callback);
            if (callback is not null)
                e.Handled = handled;
        };

        // No SynchronizationContext here, unlike the Windows host. Every Uno head starts
        // through Application.Start (Android from AndroidHost, iOS from its app delegate),
        // and that has already installed Uno's own context,
        // NativeDispatcherSynchronizationContext, which posts to the UI thread. Uno's
        // DispatcherQueueSynchronizationContext is a not-implemented stub whose Post drops
        // the callback: installed here, as WinAppSDK apps do, an await that captured it
        // never resumed (#2250).

        // WinUI control templates/styles.
        try { Resources.MergedDictionaries.Add(new XamlControlsResources()); }
        catch { /* resources already present / headless */ }

        var opts = ReactorApp.Options;

        var spec = new WindowSpec
        {
            Title = opts.WindowTitle,
            Width = opts.WindowWidth,
            Height = opts.WindowHeight,
            FullScreen = opts.FullScreen,
        };

        // Hot Reload updates a single window: give it the primary one before the
        // app's configure runs, so an app that registers its own (UseStudio) wins.
        Action<ReactorHost> configure = host =>
        {
            DevServerConnection.TryEnableHotReload(host.Window);
            opts.Configure?.Invoke(host);
        };

        // The primary window goes through the same construction path as every
        // secondary window opened later via ReactorApp.OpenWindow / UseOpenWindow.
        _primary = ReactorApp.OpenWindowCore(
            spec, opts.RootFactory, opts.RootRenderFunc, configure);
    }
}
