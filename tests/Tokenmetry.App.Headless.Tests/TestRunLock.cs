using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace Tokenmetry.App.Headless.Tests;

/// <summary>
/// 完整 headless 套件的跨进程互斥：同一台机器上同时启动多套 837+ 用例时，后启动的进程在
/// 测试程序集加载阶段等待锁，避免 2–3 套并发把内存峰值叠到 GB 级（2026-12-08 OOM 事故）。
/// <para>
/// 锁是临时目录里的独占文件句柄（<see cref="FileShare.None"/>）：进程退出/崩溃时 OS 自动释放，
/// 不会留下需要手工清理的陈旧锁。默认最多等 10 分钟，超时给出可读错误而不是静默并发。
/// </para>
/// <para>
/// 分片/CI 并行是明确要并发的场景，可设 <c>TOKENMETRY_DISABLE_TEST_RUN_LOCK=1</c> 跳过；
/// 等待时长可用 <c>TOKENMETRY_TEST_RUN_LOCK_TIMEOUT_SECONDS</c> 调整。
/// </para>
/// </summary>
internal static class TestRunLock
{
    private static FileStream? _lockStream;

    [ModuleInitializer]
    internal static void Acquire()
    {
        if (IsDisabled())
        {
            return;
        }

        var timeout = Timeout();
        var path = LockPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var started = Stopwatch.StartNew();
        var announced = false;
        while (true)
        {
            try
            {
                _lockStream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                break;
            }
            catch (IOException) when (started.Elapsed < timeout)
            {
                if (!announced)
                {
                    Console.Error.WriteLine(
                        $"[Tokenmetry.Tests] 另一套 headless 测试正在运行，等待锁：{path}（最多 {timeout.TotalSeconds:0}s）");
                    announced = true;
                }

                Thread.Sleep(500);
            }
            catch (IOException ex)
            {
                throw new TimeoutException(
                    $"等待 headless 测试锁超时（{timeout.TotalSeconds:0}s）：{path}。"
                    + "若确认没有其它测试在跑，可删除该文件，或设 TOKENMETRY_DISABLE_TEST_RUN_LOCK=1 跳过。",
                    ex);
            }
        }

        // 锁文件里写持有者 PID / 开始时间，便于人工排查“谁卡住了”。
        try
        {
            _lockStream.SetLength(0);
            var bytes = Encoding.UTF8.GetBytes($"{Environment.ProcessId} {DateTimeOffset.Now:O}{Environment.NewLine}");
            _lockStream.Write(bytes);
            _lockStream.Flush();
        }
        catch (IOException)
        {
            // 诊断信息写失败不影响锁语义。
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) => _lockStream?.Dispose();
    }

    private static bool IsDisabled() =>
        Environment.GetEnvironmentVariable("TOKENMETRY_DISABLE_TEST_RUN_LOCK") is "1" or "true" or "TRUE";

    private static TimeSpan Timeout() =>
        int.TryParse(Environment.GetEnvironmentVariable("TOKENMETRY_TEST_RUN_LOCK_TIMEOUT_SECONDS"), out var seconds)
            && seconds > 0
            ? TimeSpan.FromSeconds(seconds)
            : TimeSpan.FromSeconds(600);

    private static string LockPath() =>
        Path.Combine(Path.GetTempPath(), "tokenmetry-headless-tests.full-suite.lock");
}
