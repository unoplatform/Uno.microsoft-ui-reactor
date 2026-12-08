#nullable enable

using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.UI.Reactor;
using Uno.UI.Composition.Skia;
using Uno.UI.Hosting;
using Uno.UI.Runtime.Uwp;
using Uno.UI.Runtime.Uwp.Interop;

namespace ReactorXboxShowcase.Uwp;

public static class Program
{
	[MTAThread]
	public static void Main()
	{
		// The showcase payload isn't in this head's deps.json, so the default context can't find it on its own.
		AssemblyLoadContext.Default.Resolving += ResolveFromAppDirectory;

		UwpCoreApplication.Run(Run);
	}

	// No Windows.* type is named here: both Uno's and the WinRT projections are in scope in this head.
	private static void Run(IUwpCoreWindowAdapter adapter)
	{
		var logPath = Path.Combine(adapter.ApplicationDataRootPath, "LocalState", "uno.log");
		AppDomain.CurrentDomain.UnhandledException += (_, e) => Log(logPath, $"Unhandled: {e.ExceptionObject}");

		try
		{
			adapter = LaunchArgumentsOverride.Apply(adapter, Path.Combine(adapter.ApplicationDataRootPath, "LocalState", "launch-arguments.txt"));

			// The showcase reads its launch arguments (demo=1 starts the autoplay) from here.
			Environment.SetEnvironmentVariable("SHOWCASE_ARGS", adapter.LaunchArguments);
			Log(logPath, $"Starting on {adapter.DeviceFamily} / {adapter.DeviceForm}, arguments \"{adapter.LaunchArguments}\"");
			RunReactor(adapter);
		}
		catch (Exception ex)
		{
			Log(logPath, $"Failed: {ex}");
			throw;
		}
	}

	// Kept apart so a missing assembly surfaces inside Run's try/catch rather than while jitting Run.
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static void RunReactor(IUwpCoreWindowAdapter adapter)
	{
		// ReactorApp.Run builds the desktop host (X11, Win32...) unless told otherwise.
		ReactorApp.HostBuilderOverride = builder => builder
			.GraphicsBackend(SkiaBackend.CreateGraphicsProvider())
			.FontProvider(SkiaBackend.CreateFontProvider())
			.ImageEncoderDecoder(SkiaBackend.CreateImageDecoder())
			.GeometryFactory(SkiaBackend.CreateGeometryFactory())
			.UseUwp(adapter);

		// The showcase's top-level Program calls ReactorApp.Run, so run it as is.
		var app = Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "ReactorXboxShowcase.dll"));
		var entry = app.EntryPoint ?? throw new InvalidOperationException("ReactorXboxShowcase has no entry point");
		entry.Invoke(null, entry.GetParameters().Length == 0 ? null : [Array.Empty<string>()]);
	}

	private static Assembly? ResolveFromAppDirectory(AssemblyLoadContext context, AssemblyName name)
	{
		var path = Path.Combine(AppContext.BaseDirectory, name.Name + ".dll");
		return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
	}

	private static void Log(string path, string message)
	{
		try
		{
			File.AppendAllText(path, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
		}
		catch
		{
		}
	}
}
