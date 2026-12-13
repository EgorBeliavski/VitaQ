#pragma warning disable CS0618
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace VitaQ.Tests;

internal static class TestLimits
{
    public const int LocalQueueSize = 5;
    public const int SharedQueueSize = 100;
    public const int MaxBuilderCapacity = 5_000_000;
}

public class StringBuilderPoolTests
{
    [Fact]
    public void Get_ReturnsUsableStringBuilder()
    {
        var pool = new StringBuilderPool();

        using var pooled = pool.Get();
        pooled.Value.Append("Hello, ").Append("VitaQ");

        Assert.Equal("Hello, VitaQ", pooled.Value.ToString());
    }

    [Fact]
    public void Get_OnEmptyPool_IsCountedAsMiss()
    {
        var pool = new StringBuilderPool();

        using var pooled = pool.Get();

        Assert.Equal(1, pool.Misses);
        Assert.Equal(0, pool.Hits);
    }

    [Fact]
    public void Get_AfterDispose_ReusesSameInstance()
    {
        var pool = new StringBuilderPool();

        StringBuilder first;
        using (var a = pool.Get())
        {
            first = a.Value;
        }

        using var b = pool.Get();

        Assert.Same(first, b.Value);
        Assert.Equal(1, pool.Hits);
        Assert.Equal(1, pool.Misses);
    }

    [Fact]
    public void Get_WhileAnotherIsStillHeld_ReturnsDifferentInstance()
    {
        var pool = new StringBuilderPool();

        using var a = pool.Get();
        using var b = pool.Get();

        Assert.NotSame(a.Value, b.Value);
    }

    [Fact]
    public void ReturnedStringBuilder_IsClearedBeforeReuse()
    {
        var pool = new StringBuilderPool();

        using (var a = pool.Get())
        {
            a.Value.Append("dirty data");
        }

        using var b = pool.Get();
        Assert.Equal(0, b.Value.Length);
    }

    [Fact]
    public void StringBuilder_ExceedingMaxCapacity_IsNotPooled()
    {
        var pool = new StringBuilderPool();

        using (var a = pool.Get())
        {
            a.Value.Capacity = TestLimits.MaxBuilderCapacity + 1;
        }

        using var b = pool.Get();

        Assert.Equal(2, pool.Misses);
        Assert.Equal(0, pool.Hits);
        Assert.True(b.Value.Capacity <= TestLimits.MaxBuilderCapacity);
    }

    [Fact]
    public void TwoPools_DoNotShareObjects()
    {
        var poolA = new StringBuilderPool();
        var poolB = new StringBuilderPool();

        StringBuilder fromA;
        using (var a = poolA.Get())
        {
            fromA = a.Value;
        }

        using var b = poolB.Get();

        Assert.NotSame(fromA, b.Value);
        Assert.Equal(1, poolB.Misses);
    }
}

public class ListPoolTests
{
    [Fact]
    public void ReturnedList_IsClearedButSameInstanceIsReused()
    {
        var pool = new ListPool<int>();

        List<int> first;
        using (var a = pool.Get())
        {
            first = a.Value;
            a.Value.AddRange(new[] { 1, 2, 3 });
        }

        using var b = pool.Get();

        Assert.Same(first, b.Value);
        Assert.Empty(b.Value);
    }

    [Fact]
    public void ListPool_WorksWithReferenceTypes()
    {
        var pool = new ListPool<string>();

        using (var a = pool.Get())
        {
            a.Value.Add("one");
            a.Value.Add("two");
            Assert.Equal(2, a.Value.Count);
        }

        using var b = pool.Get();
        Assert.Empty(b.Value);
        Assert.Equal(1, pool.Hits);
    }
}

public class PooledObjectTests
{
    [Fact]
    public void Value_AfterDispose_ThrowsObjectDisposedException()
    {
        var pool = new StringBuilderPool();
        var pooled = pool.Get();
        pooled.Dispose();

        Assert.Throws<ObjectDisposedException>(() => pooled.Value);
    }

    [Fact]
    public void Dispose_CalledTwice_ReturnsObjectOnlyOnce()
    {
        var pool = new StringBuilderPool();
        var pooled = pool.Get();

        pooled.Dispose();
        pooled.Dispose();

        Assert.Equal(0, pool.ActiveCount);

        using var a = pool.Get();
        using var b = pool.Get();
        Assert.NotSame(a.Value, b.Value);
    }

    [Fact]
    public void ExceptionInsideUsing_StillReturnsObjectToPool()
    {
        var pool = new StringBuilderPool();

        try
        {
            using var pooled = pool.Get();
            pooled.Value.Append("about to fail");
            throw new InvalidOperationException("boom");
        }
        catch (InvalidOperationException)
        {
        }

        Assert.Equal(0, pool.ActiveCount);

        using var next = pool.Get();
        Assert.Equal(1, pool.Hits);
    }

    [Fact]
    public void SafeApi_GetWithUsing_DoesNotAllocate()
    {
        var pool = new StringBuilderPool();

        for (int i = 0; i < 1_000; i++)
        {
            using var warm = pool.Get();
            warm.Value.Append('x');
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1_000; i++)
        {
            using var pooled = pool.Get();
            pooled.Value.Append('x');
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(allocated < 1024, $"Allocated {allocated} bytes");
    }
}

public class MetricsAndLimitsTests
{
    [Fact]
    public void ActiveCount_TracksObjectsCurrentlyBorrowed()
    {
        var pool = new StringBuilderPool();

        var a = pool.Get();
        var b = pool.Get();
        var c = pool.Get();
        Assert.Equal(3, pool.ActiveCount);

        b.Dispose();
        Assert.Equal(2, pool.ActiveCount);

        a.Dispose();
        c.Dispose();
        Assert.Equal(0, pool.ActiveCount);
    }

    [Fact]
    public void BorrowAndReturn_ManualApi_ReusesInstance()
    {
        var pool = new StringBuilderPool();

        var sb = pool.Borrow();
        try
        {
            sb.Append("manual");
        }
        finally
        {
            pool.Return(sb);
        }

        Assert.Same(sb, pool.Borrow());
    }

    [Fact]
    public void Return_Null_IsIgnored()
    {
        var pool = new StringBuilderPool();

        var ex = Record.Exception(() => pool.Return(null!));

        Assert.Null(ex);
        Assert.Equal(0, pool.ActiveCount);
    }

    [Fact]
    public void PreWarm_RemovesColdStartMisses()
    {
        var pool = new StringBuilderPool();
        pool.PreWarm(3);

        var held = new List<StringBuilder> { pool.Borrow(), pool.Borrow(), pool.Borrow() };

        Assert.Equal(3, pool.Hits);
        Assert.Equal(0, pool.Misses);
        Assert.Equal(3, held.Distinct().Count());
    }

    [Fact]
    public void PreWarm_BeyondLocalQueueSize_SpillsToSharedPool()
    {
        var pool = new ListPool<int>();
        pool.PreWarm(10);

        var held = Enumerable.Range(0, 10).Select(_ => pool.Borrow()).ToList();

        Assert.Equal(10, pool.Hits);
        Assert.Equal(0, pool.Misses);
    }

    [Fact]
    public void PreWarm_DoesNotChangeActiveCount()
    {
        var pool = new StringBuilderPool();

        pool.PreWarm(10);
        Assert.Equal(0, pool.ActiveCount);

        using var pooled = pool.Get();
        Assert.Equal(1, pool.ActiveCount);
    }

    [Fact]
    public void Clear_DropsPooledObjectsAndResetsMetrics()
    {
        var pool = new StringBuilderPool();
        pool.PreWarm(5);

        pool.Clear();

        Assert.Equal(0, pool.Hits);
        Assert.Equal(0, pool.Misses);

        using var pooled = pool.Get();
        Assert.Equal(1, pool.Misses);
        Assert.Equal(0, pool.Hits);
    }

    [Theory]
    [InlineData(3, 3)]
    [InlineData(10, 10)]
    [InlineData(105, 105)]
    [InlineData(150, 105)]
    public void RetentionLimits_LocalHoldsFive_SharedHoldsHundred(int count, int expectedHits)
    {
        Assert.Equal(105, TestLimits.LocalQueueSize + TestLimits.SharedQueueSize);

        var pool = new ListPool<int>();

        var firstRound = Enumerable.Range(0, count).Select(_ => pool.Borrow()).ToList();
        foreach (var list in firstRound) pool.Return(list);

        var secondRound = Enumerable.Range(0, count).Select(_ => pool.Borrow()).ToList();

        Assert.Equal(expectedHits, pool.Hits);
        Assert.Equal(count + (count - expectedHits), pool.Misses);
    }
}

public class ConcurrencyTests
{
    [Fact]
    public void ParallelUse_KeepsMetricsConsistentAndObjectsClean()
    {
        var pool = new StringBuilderPool();
        const int iterations = 10_000;
        int dirty = 0;

        Parallel.For(0, iterations, _ =>
        {
            using var pooled = pool.Get();

            if (pooled.Value.Length != 0) Interlocked.Increment(ref dirty);
            pooled.Value.Append("payload");
        });

        Assert.Equal(0, dirty);
        Assert.Equal(0, pool.ActiveCount);
        Assert.Equal(iterations, pool.Hits + pool.Misses);
    }

    [Fact]
    public void ObjectsReturnedOnAnotherThread_AreAvailableViaSharedPool()
    {
        var pool = new StringBuilderPool();

        var worker = new Thread(() =>
        {
            var held = new List<StringBuilder>();
            for (int i = 0; i < 10; i++) held.Add(pool.Borrow());
            foreach (var sb in held) pool.Return(sb);
        });
        worker.Start();
        worker.Join();

        var borrowed = new List<StringBuilder>();
        for (int i = 0; i < TestLimits.LocalQueueSize; i++) borrowed.Add(pool.Borrow());

        Assert.Equal(5, pool.Hits);
        Assert.Equal(10, pool.Misses);
    }
}

public class DependencyInjectionTests
{
    [Fact]
    public void AddStringBuilderPool_RegistersSingleton()
    {
        var services = new ServiceCollection().AddStringBuilderPool();

        var descriptor = Assert.Single(services);
        Assert.Equal(typeof(ISafePool<StringBuilder>), descriptor.ServiceType);
        Assert.Equal(ServiceLifetime.Singleton, descriptor.Lifetime);

        var pool = Assert.IsType<StringBuilderPool>(descriptor.ImplementationInstance);
        using var pooled = pool.Get();
        pooled.Value.Append("resolved from DI");
        Assert.Equal("resolved from DI", pooled.Value.ToString());
    }

    [Fact]
    public void AddListPool_RegistersSingletonPerElementType()
    {
        var services = new ServiceCollection()
            .AddListPool<int>()
            .AddListPool<string>();

        var types = services.Select(d => d.ServiceType).ToList();

        Assert.Equal(2, services.Count);
        Assert.Contains(typeof(ISafePool<List<int>>), types);
        Assert.Contains(typeof(ISafePool<List<string>>), types);
        Assert.All(services, d => Assert.Equal(ServiceLifetime.Singleton, d.Lifetime));
    }
}