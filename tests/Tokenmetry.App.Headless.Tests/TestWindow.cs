using Tokenmetry.Infrastructure.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Threading;
using Tokenmetry.App.Services;
using Tokenmetry.App.Views;
using Tokenmetry.Core.Models;
using Xunit.v3;

namespace Tokenmetry.App.Headless.Tests;

/// <summary>
/// headless 测试专用 Window：构造即登记到进程级跟踪表，用例结束后由
/// <see cref="CloseHeadlessWindowsAttribute"/> 统一关闭。UI 用例常忘记 Close，
/// 打开的窗口会钉住 Skia 渲染表面与整棵视觉树，在单进程跑完 800+ 用例后累积到数 GB。
/// </summary>
internal class TestWindow : Window
{
    public TestWindow() => TestWindowTracker.Register(this);

    protected override void OnClosed(EventArgs e)
    {
        TestWindowTracker.Unregister(this);
        (DataContext as IDisposable)?.Dispose();
        base.OnClosed(e);
    }
}

/// <summary>headless 测试专用 MainWindow（同 <see cref="TestWindow"/> 的登记/回收语义）。</summary>
internal sealed class TestMainWindow : MainWindow
{
    public TestMainWindow() => TestWindowTracker.Register(this);

    public TestMainWindow(AppSettings? settings, IAppSettingsStore? settingsStore)
        : base(settings, settingsStore) => TestWindowTracker.Register(this);

    protected override void OnClosed(EventArgs e)
    {
        TestWindowTracker.Unregister(this);
        base.OnClosed(e);
    }
}

/// <summary>测试窗口跟踪表：弱引用持有，窗口已关闭/回收的条目自动忽略。</summary>
internal static class TestWindowTracker
{
    private static readonly List<WeakReference<Window>> Windows = new();

    public static void Register(Window window)
    {
        lock (Windows)
        {
            Windows.Add(new WeakReference<Window>(window));
        }
    }

    public static void Unregister(Window window)
    {
        lock (Windows)
        {
            Windows.RemoveAll(reference =>
                !reference.TryGetTarget(out var target) || ReferenceEquals(target, window));
        }
    }

    /// <summary>关闭全部仍存活的测试窗口；在 UI 线程调用。</summary>
    public static void CloseAll()
    {
        Window[] alive;
        lock (Windows)
        {
            alive = Windows
                .Select(reference => reference.TryGetTarget(out var window) ? window : null)
                .Where(window => window is not null)
                .ToArray()!;
            Windows.Clear();
        }

        foreach (var window in alive)
        {
            try
            {
                // MainWindow.OnClosing 会把「用户关窗」改成缩到托盘并取消 Close()，直接 Close()
                // 在 headless 里不会脱树。先显式摘掉 Content / DataContext：Heatmap 等控件因此
                // 一定收到 Detached 并退订，外壳 VM 也一定被 Dispose；窗口本身留给平台回收。
                var dataContext = window.DataContext;
                window.Content = null;
                window.DataContext = null;
                (dataContext as IDisposable)?.Dispose();
                window.Close();
            }
            catch (Exception)
            {
                // 已关闭 / 平台已拆：用例结束收尾不应把测试拖红。
            }
        }

        Dispatcher.UIThread.RunJobs();
    }
}

/// <summary>
/// 每条用例结束后关闭本用例创建、但忘记 Close 的测试窗口。
/// xUnit v3 的 <see cref="IBeforeAfterTestAttribute"/> 支持程序集级挂载（见 AssemblySettings.cs），
/// 不需要逐个测试类实现 IDisposable。
/// </summary>
[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class CloseHeadlessWindowsAttribute : Attribute, IBeforeAfterTestAttribute
{
    public void Before(MethodInfo methodUnderTest, IXunitTest test)
    {
    }

    public void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            TestWindowTracker.CloseAll();
        }
        else
        {
            Dispatcher.UIThread.Invoke(TestWindowTracker.CloseAll);
        }
    }
}
