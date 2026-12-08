using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Tokenmetry.App.Common;

/// <summary>
/// 弱引用事件源：普通实例方法订阅者只被弱引用持有——实例失去全部强引用后，订阅随 GC 消失，
/// 不需要显式退订。用于进程级单例上的事件（<see cref="Localization.Translations"/>、同步/更新服务等），
/// 避免测试或页面重建时把整棵 ViewModel / 服务图钉死在单例上。
/// <para>
/// 匿名 lambda（编译器生成的闭包）与静态方法仍按强引用保存：闭包常常没有别的强引用持有人，
/// 若也弱持有会在下一次 GC 后无声丢订阅。判定规则见 <see cref="RequiresStrongRoot"/>。
/// </para>
/// <para>事件回调在锁外调用；订阅/退订可跨线程，回调快照保证枚举期间集合不被修改。</para>
/// </summary>
public abstract class WeakEvent<TDelegate> where TDelegate : Delegate
{
    private readonly ConditionalWeakTable<object, List<TDelegate>> _byTarget = new();
    private readonly List<TDelegate> _strongHandlers = new();
    private readonly object _gate = new();

    /// <summary>订阅。重复订阅与普通事件语义一致（回调会重复触发）。</summary>
    public void Add(TDelegate? handler)
    {
        if (handler is null)
        {
            return;
        }

        foreach (var item in handler.GetInvocationList())
        {
            var typed = (TDelegate)item;
            lock (_gate)
            {
                if (RequiresStrongRoot(typed))
                {
                    _strongHandlers.Add(typed);
                }
                else
                {
                    _byTarget.GetOrCreateValue(typed.Target!).Add(typed);
                }
            }
        }
    }

    /// <summary>退订。按「目标实例 + 方法」匹配，和普通事件的委托相等性一致。</summary>
    public void Remove(TDelegate? handler)
    {
        if (handler is null)
        {
            return;
        }

        foreach (var item in handler.GetInvocationList())
        {
            var typed = (TDelegate)item;
            lock (_gate)
            {
                if (RequiresStrongRoot(typed))
                {
                    _strongHandlers.RemoveAll(existing => existing.Equals(typed));
                }
                else if (_byTarget.TryGetValue(typed.Target!, out var list))
                {
                    list.RemoveAll(existing => existing.Equals(typed));
                    if (list.Count == 0)
                    {
                        _byTarget.Remove(typed.Target!);
                    }
                }
            }
        }
    }

    /// <summary>取当前存活订阅者的快照；已死的目标由 <see cref="ConditionalWeakTable{TKey,TValue}"/> 自动清除。</summary>
    protected TDelegate[] Snapshot()
    {
        lock (_gate)
        {
            var handlers = new List<TDelegate>(_strongHandlers.Count + 8);
            handlers.AddRange(_strongHandlers);
            foreach (var pair in _byTarget)
            {
                // CWT 的 ephemeron 语义：键（订阅者实例）仍存活才会出现在枚举里；
                // 值里的委托强引用键，但不会反过来把键钉活。
                handlers.AddRange(pair.Value);
            }

            return handlers.ToArray();
        }
    }

    /// <summary>
    /// 静态方法、值类型目标与编译器生成的闭包保持强引用；普通实例方法走弱引用。
    /// 这条分界保证「测试里临时写的 inline lambda」仍能收到事件，而 ViewModel/服务的具名处理方法
    /// 不再被单例事件钉死。
    /// </summary>
    private static bool RequiresStrongRoot(TDelegate handler)
    {
        var target = handler.Target;
        if (target is null)
        {
            return true;
        }

        var type = target.GetType();
        return type.IsValueType
            || type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false);
    }
}

/// <summary><see cref="INotifyPropertyChanged.PropertyChanged"/> 的弱引用实现。</summary>
public sealed class WeakPropertyChangedEvent : WeakEvent<PropertyChangedEventHandler>
{
    public void Raise(object? sender, PropertyChangedEventArgs e)
    {
        foreach (var handler in Snapshot())
        {
            handler(sender, e);
        }
    }

    /// <summary>
    /// 一次切换对全部属性名广播：只取一次快照，避免 <see cref="Localization.Translations"/>
    /// 这种「几百个属性 × 全部订阅者」的切换路径反复分配快照。
    /// </summary>
    public void Raise(object? sender, IEnumerable<string> propertyNames)
    {
        var handlers = Snapshot();
        foreach (var name in propertyNames)
        {
            var args = new PropertyChangedEventArgs(name);
            foreach (var handler in handlers)
            {
                handler(sender, args);
            }
        }
    }
}

/// <summary>无参数委托（Action）的弱引用实现。</summary>
public sealed class WeakActionEvent : WeakEvent<Action>
{
    public void Raise()
    {
        foreach (var handler in Snapshot())
        {
            handler();
        }
    }
}

/// <summary>单参数委托（Action&lt;T&gt;）的弱引用实现。</summary>
public sealed class WeakActionEvent<T> : WeakEvent<Action<T>>
{
    public void Raise(T arg)
    {
        foreach (var handler in Snapshot())
        {
            handler(arg);
        }
    }
}

/// <summary><see cref="EventHandler"/> 的弱引用实现。</summary>
public sealed class WeakEventHandler : WeakEvent<EventHandler>
{
    public void Raise(object? sender, EventArgs e)
    {
        foreach (var handler in Snapshot())
        {
            handler(sender, e);
        }
    }
}

/// <summary><see cref="EventHandler{T}"/> 的弱引用实现。</summary>
public sealed class WeakEventHandler<T> : WeakEvent<EventHandler<T>>
{
    public void Raise(object? sender, T e)
    {
        foreach (var handler in Snapshot())
        {
            handler(sender, e);
        }
    }
}
