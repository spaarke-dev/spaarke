using System.Reflection;

namespace Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

/// <summary>
/// A double registered once in a shared host that forwards to the current test's implementation (bff-test-host-sharing-r1
/// FR-03; generalises <c>SwitchableRetrievalAccessTrim</c>). It never answers with a default: calling it while no
/// implementation is set throws <see cref="SlotNotSetException"/>, whose message names <typeparamref name="T"/>, so a test
/// cannot pass on a double an earlier test left behind or on a permissive default.
/// </summary>
/// <remarks>
/// Create it with <see cref="SharedHostFixture.CreateSlot{T}"/> so <see cref="SharedHostFixture.BeginTest"/> unsets it
/// before every test. For an interface, register <see cref="Proxy"/> in the host once
/// (<c>services.AddSingleton&lt;IFoo&gt;(slot.Proxy)</c>); for a class (an in-memory world), forwarding code reads
/// <see cref="Current"/>. The proxy forwards through reflection over the interface's public members, so a method with a
/// ref-struct parameter (<c>Span&lt;T&gt;</c>) cannot be forwarded: for such an interface, write a forwarder over
/// <see cref="Current"/>.
/// </remarks>
public sealed class Slot<T> where T : class
{
    private readonly Lazy<T> _proxy;
    private T? _current;

    public Slot()
    {
        _proxy = new Lazy<T>(CreateProxy, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>True when the current test has set an implementation.</summary>
    public bool IsSet => Volatile.Read(ref _current) is not null;

    /// <summary>The current test's implementation; throws <see cref="SlotNotSetException"/> when none is set.</summary>
    public T Current => Volatile.Read(ref _current) ?? throw new SlotNotSetException(typeof(T));

    /// <summary>
    /// An instance of <typeparamref name="T"/> (an interface) whose every call goes to <see cref="Current"/> at call time.
    /// Exceptions thrown by the implementation reach the caller unwrapped.
    /// </summary>
    public T Proxy => _proxy.Value;

    /// <summary>Sets the implementation calls forward to, until the next <see cref="Reset"/>.</summary>
    public void Set(T implementation)
    {
        Volatile.Write(ref _current, implementation);
    }

    /// <summary>Unsets the implementation; <see cref="SharedHostFixture.BeginTest"/> calls it for a slot it created.</summary>
    public void Reset() => Volatile.Write(ref _current, null);

    private T CreateProxy()
    {
        if (!typeof(T).IsInterface)
        {
            throw new InvalidOperationException(
                $"Slot<{typeof(T).FullName}>.Proxy needs an interface type; forward to Slot.Current for a class.");
        }

        var proxy = DispatchProxy.Create<T, Forwarder>();
        ((Forwarder)(object)proxy).Slot = this;
        return proxy;
    }

    /// <summary>Forwards each interface call to the slot's current implementation (public interface members only).</summary>
    private class Forwarder : DispatchProxy
    {
        internal Slot<T>? Slot { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            var current = Slot!.Current;
            return targetMethod.Invoke(current, BindingFlags.DoNotWrapExceptions, binder: null, args, culture: null);
        }
    }
}

/// <summary>A <see cref="Slot{T}"/> was called while no implementation was set (FR-03). The message names the slot's type.</summary>
public sealed class SlotNotSetException : InvalidOperationException
{
    public SlotNotSetException(Type slotType)
        : base(
            $"Slot<{slotType.FullName}> was called with no implementation set. The test that calls it must set it " +
            "(slot.Set(...)); SharedHostFixture.BeginTest() unsets every slot before each test.")
    {
        SlotType = slotType;
    }

    /// <summary>The slot's <c>T</c>.</summary>
    public Type SlotType { get; }
}
