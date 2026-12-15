using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GitOwnerSelector;

public partial class App : Application
{
	protected override void OnStartup(StartupEventArgs e)
	{
		int num = e.Args.Length;
		bool flag = (uint)(num - 2) <= 1u;
		if (flag && e.Args[0] == "--render-preview")
		{
			MainWindow window = new MainWindow();
			if (e.Args.Length == 3 && e.Args[2] == "folders")
			{
				window.ShowFolderPreview();
			}
			if (e.Args.Length == 3 && e.Args[2] == "scan")
			{
				window.ShowScanPreview();
			}
			window.WindowStartupLocation = WindowStartupLocation.Manual;
			window.Left = -20000.0;
			window.Top = -20000.0;
			window.ShowInTaskbar = false;
			window.Show();
			((DispatcherObject)this).Dispatcher.InvokeAsync((Action)(() =>
			{
				window.UpdateLayout();
				FrameworkElement frameworkElement = window;
				RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap((int)frameworkElement.ActualWidth, (int)frameworkElement.ActualHeight, 96.0, 96.0, PixelFormats.Pbgra32);
				renderTargetBitmap.Render(frameworkElement);
				PngBitmapEncoder pngBitmapEncoder = new PngBitmapEncoder
				{
					Frames = { BitmapFrame.Create(renderTargetBitmap) }
				};
				using (FileStream stream = File.Create(Path.GetFullPath(e.Args[1])))
				{
					pngBitmapEncoder.Save(stream);
				}
				Shutdown();
			}), (DispatcherPriority)2);
		}
		else
		{
			base.OnStartup(e);
			new MainWindow().Show();
		}
	}
}
