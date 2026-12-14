using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScreenShift.Core;

namespace ScreenShift.UI;

/// <summary>
/// Development aid ("--dev --snap"): renders every page of the main window, the tray menu and the tray flyout to PNG
/// files in the dev data folder, then exits. Lets the UI be checked without clicking through it.
/// </summary>
public static class DevSnap
{
    public static readonly bool Active = SettingsStore.Dev && Environment.GetCommandLineArgs().Contains("--snap");
    const double Scale = 1.5;   // sharper pictures for the README

    public static async Task Run(App app, Func<Window> showMain, Action<int> selectPage, Func<Window> showMenu, Func<Window> showFlyout)
    {
        var dir = Path.Combine(SettingsStore.Dir, "snaps");
        Directory.CreateDirectory(dir);
        try
        {
            var main = showMain();
            main.Height = 2000;
            main.Width = 1100;
            for (int i = 0; i <= MainWindow.NavSettings; i++)
            {
                selectPage(i);
                await Settle(main);
                Save(main, Path.Combine(dir, $"page{i}.png"));
            }
            main.Hide();

            var menu = showMenu();
            await Settle(menu);
            Save(menu, Path.Combine(dir, "menu.png"));
            menu.Hide();

            var fly = showFlyout();
            await Settle(fly);
            Save(fly, Path.Combine(dir, "flyout.png"));
            fly.Hide();
        }
        catch (Exception ex) { Log.Write("Snap failed: " + ex); }
        app.ExitApp();
    }

    static async Task Settle(Window w)
    {
        for (int i = 0; i < 4; i++)
        {
            await w.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(250);
        }
        w.UpdateLayout();
    }

    static void Save(Window w, string path)
    {
        if (w.Content is not FrameworkElement root) return;
        int width = (int)Math.Ceiling(root.ActualWidth), height = (int)Math.Ceiling(root.ActualHeight);
        if (width < 2 || height < 2) return;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = (Brush)Application.Current.FindResource("SolidBackgroundFillColorBaseBrush");
            dc.DrawRectangle(bg, null, new Rect(0, 0, width, height));
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, width, height));
        }
        var bmp = new RenderTargetBitmap((int)(width * Scale), (int)(height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}
