using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Tokenmetry.App.Common;
using Tokenmetry.App.Localization;
using Xunit;

namespace Tokenmetry.App.Tests.Common;

/// <summary>
/// 弱引用事件源回归锁：进程级单例（Translations / 更新 / 同步）不得把重建的 ViewModel 钉死，
/// 同时 inline lambda 必须保持强引用，避免测试里临时订阅被 GC 无声丢掉。
/// </summary>
public class WeakEventTests
{
    private sealed class Subscriber
    {
        public int Count { get; private set; }

        public void OnChanged(object? sender, PropertyChangedEventArgs e) => Count++;
    }

    [Fact]
    public void Named_instance_subscriber_is_weakly_held_and_collectable()
    {
        var source = new WeakPropertyChangedEvent();
        var weak = SubscribeAndDrop(source);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(weak.IsAlive, "具名实例方法订阅者应可被 GC 回收");
        source.Raise(null, new PropertyChangedEventArgs("x"));
    }

    [Fact]
    public void Live_subscriber_receives_and_remove_stops_delivery()
    {
        var source = new WeakPropertyChangedEvent();
        var subscriber = new Subscriber();
        source.Add(subscriber.OnChanged);

        source.Raise(null, new PropertyChangedEventArgs("first"));
        Assert.Equal(1, subscriber.Count);

        source.Remove(subscriber.OnChanged);
        source.Raise(null, new PropertyChangedEventArgs("second"));
        Assert.Equal(1, subscriber.Count);
        GC.KeepAlive(subscriber);
    }

    [Fact]
    public void Inline_lambda_stays_strong()
    {
        var source = new WeakPropertyChangedEvent();
        var count = 0;
        source.Add((_, _) => count++);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        source.Raise(null, new PropertyChangedEventArgs("x"));
        Assert.Equal(1, count);
    }

    [Fact]
    public void Translations_singleton_does_not_root_named_subscriber()
    {
        var weak = SubscribeTranslationsAndDrop();

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(weak.IsAlive, "Translations 是进程级单例，不能把具名订阅者钉死");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SubscribeAndDrop(WeakPropertyChangedEvent source)
    {
        var subscriber = new Subscriber();
        source.Add(subscriber.OnChanged);
        return new WeakReference(subscriber);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference SubscribeTranslationsAndDrop()
    {
        var subscriber = new Subscriber();
        Translations.Instance.PropertyChanged += subscriber.OnChanged;
        return new WeakReference(subscriber);
    }
}
