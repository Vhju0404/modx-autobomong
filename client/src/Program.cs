using System;
using System.IO;
using System.Threading;

public static class Program
{
    public static int Main(string[] args)
    {
        if (args != null)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--selftest")
                    return ModKit.ModSelfTest.Run();
            }
        }
		CrashDiagnostics.Start(ExtractLogTag(args));
		try
		{
			int result = Run(args);
			CrashDiagnostics.Complete();
			return result;
		}
		catch (Exception ex)
		{
			CrashDiagnostics.Failure(ex);
			try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "crash-pid" + Environment.ProcessId + ".log"), DateTime.Now + Environment.NewLine + ex); }
			catch { }
			return 1;
		}
	}

    private static string ExtractLogTag(string[] args)
    {
        if (args == null) return null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "--account-id" || args[i] == "--user")
                return args[i + 1];
        }
        return null;
    }

	private static int Run(string[] args)
	{
        int frames = 0;
        string shot = null;
        string frameMetricsPath = null;
		string memoryMetricsPath = null;
		bool useWindowSurfacePresenter = true;
		if (Thread.CurrentThread.Name == null) Thread.CurrentThread.Name = "Main";
		global::GameApplication.mainThreadName = Thread.CurrentThread.Name;
		GameSettings settings = SettingsStore.Load();
		int winW = settings.Width;
		int winH = settings.Height;
		bool cliSizeSet = false;
		int? requestedZoom = settings.Zoom == 0 ? (int?)null : settings.Zoom;
        Win32Host host = new Win32Host();

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a == "--frames" && i + 1 < args.Length) frames = int.Parse(args[++i]);
            else if (a == "--shot" && i + 1 < args.Length) shot = args[++i];
            else if (a == "--frame-metrics" && i + 1 < args.Length) frameMetricsPath = args[++i];
			else if (a == "--memory-metrics" && i + 1 < args.Length) memoryMetricsPath = args[++i];
            else if (a == "--zoom" && i + 1 < args.Length) requestedZoom = int.Parse(args[++i]);
            else if (a == "--size" && i + 1 < args.Length)
            {
                string[] p = args[++i].Split('x');
                winW = int.Parse(p[0]); winH = int.Parse(p[1]);
                cliSizeSet = true;
            }
            else if (a == "--click" && i + 1 < args.Length)
            {
                string[] p = args[++i].Split(',');
                host.AddClick(int.Parse(p[0]), int.Parse(p[1]),
                    p.Length > 2 ? int.Parse(p[2]) : 100);
            }
            else if (a == "--key" && i + 1 < args.Length)
            {
                string[] p = args[++i].Split(',');
                host.AddKey(int.Parse(p[0]), p.Length > 1 ? int.Parse(p[1]) : 100);
            }
            else if (a == "--fonttest")
            {
                Win32Host.FontTest = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                    Win32Host.FontTestOut = args[++i];
            }
		else if (a == "--empty") Win32Host.Empty = true;
			else if (a == "--software-presenter") useWindowSurfacePresenter = false;
        }

        // Đọc trước launch JSON (--stdin-launch) để áp dụng đúng kích thước cửa sổ từ QLTK ngay từ khung hình đầu.
        ModKit.ModConfig.ParseArgs(args);
        if (!cliSizeSet && ModKit.ModConfig.WindowWidth > 0 && ModKit.ModConfig.WindowHeight > 0)
        {
            (int frameW, int frameH, int autoZoom) = ComputeManagedCanvasLayout(ModKit.ModConfig.WindowWidth, ModKit.ModConfig.WindowHeight, requestedZoom);
            winW = frameW;
            winH = frameH;
            requestedZoom = autoZoom;
            host.InitialOuterWidth = ModKit.ModConfig.WindowWidth;
            host.InitialOuterHeight = ModKit.ModConfig.WindowHeight;
        }

        int zoom = requestedZoom ?? ((long)winW * winH < 480000 ? 1 : 2);
        if (zoom < 1) zoom = 1;
        if (zoom > 4) zoom = 4;
        AssetCatalog.Zoom = zoom;
		mGraphics.zoomLevel = zoom;
		host.UseWindowSurfacePresenter = useWindowSurfacePresenter;
		ModKit.ModHost.Initialize(args, host);
		GameRuntime runtime = new GameRuntime(host);
		try { return runtime.Run(frames, shot, winW, winH, frameMetricsPath, memoryMetricsPath); }
		finally { ModKit.ModHost.Shutdown(); }
    }

    /// <summary>
    /// Tính kích thước canvas nội bộ cho chế độ quản lý QLTK: luôn đủ rộng (logical >= 400x240 tại zoom=2)
    /// để UI game NRO không bị cắt mép kể cả khi cửa sổ thu nhỏ 180x120 / 380x240, đồng thời giữ đúng tỷ lệ khung hình.
    /// </summary>
    public static (int frameW, int frameH, int zoom) ComputeManagedCanvasLayout(int outerW, int outerH, int? requestedZoom)
    {
        int w = System.Math.Clamp(outerW, 160, 1920);
        int h = System.Math.Clamp(outerH, 110, 1080);
        int z = requestedZoom.HasValue ? System.Math.Clamp(requestedZoom.Value, 1, 4) : 2;
        int estCliW = System.Math.Max(120, w - 16);
        int estCliH = System.Math.Max(80, h - 39);
        int minH = z >= 2 ? 480 : 300;
        int minW = z >= 2 ? 800 : 480;
        int maxW = z >= 2 ? 1280 : 800;
        int maxH = z >= 2 ? 720 : 480;

        int fh = System.Math.Clamp(estCliH, minH, maxH);
        int fw = (int)System.Math.Round((double)fh * estCliW / estCliH);
        if (fw < minW)
        {
            fw = minW;
            fh = System.Math.Clamp((int)System.Math.Round((double)fw * estCliH / estCliW), minH, maxH);
        }
        fw = System.Math.Clamp(fw, minW, maxW);
        fw = (fw + 1) & ~1;
        fh = (fh + 1) & ~1;
        return (fw, fh, z);
    }
}
