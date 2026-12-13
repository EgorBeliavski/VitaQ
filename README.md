# VitaQ.ObjectPool

[![CI](https://github.com/EgorBeliavski/VitaQ/actions/workflows/ci.yml/badge.svg)](https://github.com/EgorBeliavski/VitaQ/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/VitaQ.ObjectPool.svg)](https://www.nuget.org/packages/VitaQ.ObjectPool)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

A thread-safe object pool for .NET with automatic cleanup, a safe `using`-based API, built-in OpenTelemetry-compatible metrics and Dependency Injection support. Ready-made pools for `StringBuilder` and `List<T>`.

## Features

- **Safe by default:** `Get()` + `using` always returns the object, even if an exception is thrown.
- **Allocation-free `Get()`:** `PooledObject<T>` is a struct and the return callback is created once per pool (covered by a unit test).
- **Hybrid pooling:** a small per-thread queue for the hot path plus a shared `ConcurrentQueue<T>` for overflow and cross-thread reuse.
- **Automatic cleanup:** `StringBuilder` is reset (`Length = 0`), `List<T>` is cleared before reuse.
- **Memory guard:** oversized `StringBuilder` instances (> 5,000,000 chars) are not kept in the pool.
- **Metrics:** hits, misses and active objects are exposed through `System.Diagnostics.Metrics`.
- **Warm-up:** `PreWarm(count)` fills the pool in advance to avoid cold-start misses.
- **DI-ready:** one-line registration for `Microsoft.Extensions.DependencyInjection`.
- **Tested:** 28 xUnit tests (single-thread, concurrency, limits, DI), run on every push by GitHub Actions.

## Installation

```bash
dotnet add package VitaQ.ObjectPool
```

Targets `net8.0`.

## Quick start

### StringBuilder

```csharp
using VitaQ;

var pool = new StringBuilderPool();

using var sb = pool.Get();
sb.Value.Append("Hello, ");
sb.Value.AppendLine("World!");
Console.WriteLine(sb.Value.ToString());
// the builder goes back to the pool here
```

### List&lt;T&gt;

```csharp
using VitaQ;

var pool = new ListPool<int>();

using var list = pool.Get();
list.Value.Add(1);
list.Value.Add(2);
// the list is cleared and goes back to the pool here
```

## Safe and manual API

**Safe API (recommended):** `Get()` returns a `PooledObject<T>`; disposing it returns the object.

```csharp
using var sb = pool.Get();
sb.Value.Append("data");
```

**Manual API:** `Borrow()` / `Return()`. Use it only when `using` does not fit your code, and always return the object in `finally`.

```csharp
var sb = pool.Borrow();
try
{
    sb.Append("data");
}
finally
{
    pool.Return(sb);
}
```

Forgetting `Return()` means the object is never reused and `app.state.active` keeps growing.

## Dependency Injection

```csharp
builder.Services.AddStringBuilderPool();
builder.Services.AddListPool<int>();
```

Pools are registered as singletons. Inject the interface, not the concrete class:

```csharp
public class MyService
{
    private readonly ISafePool<StringBuilder> _pool;

    public MyService(ISafePool<StringBuilder> pool) => _pool = pool;

    public string Build()
    {
        using var sb = _pool.Get();
        sb.Value.Append("Data");
        return sb.Value.ToString();
    }
}
```

## How it works

1. `Borrow()` first looks in the current thread's private queue (no contention).
2. If it is empty, it tries the shared `ConcurrentQueue<T>`.
3. If both are empty, a new object is created (a *miss*).
4. On return the object is cleaned and stored: first in the thread's queue, then in the shared queue, otherwise it is left to the GC.

| Setting | Value | Meaning |
|---|---|---|
| Per-thread queue size | 5 | Objects kept per thread |
| Shared queue size | 100 | Objects kept for all threads |
| Max `StringBuilder` capacity | 5,000,000 chars | Larger builders are not pooled |
| Default `StringBuilder` capacity | 256 | Initial capacity of new builders |

These values are currently fixed in the source.

## Metrics

Each pool publishes observable gauges on a `Meter` named `VitaQ`:

| Instrument | Meaning |
|---|---|
| `app.state.hits` | Objects reused from the pool. High is good. |
| `app.state.misses` | New objects created because the pool was empty. High means you should use `PreWarm()`. |
| `app.state.active` | Objects currently borrowed. Should be close to 0 when idle; constantly growing values point to a leak. |

Subscribe with OpenTelemetry:

```csharp
builder.Services.AddOpenTelemetry()
    .WithMetrics(m => m.AddMeter("VitaQ"));
```

The properties `Hits`, `Misses` and `ActiveCount` on the pool classes still work but are marked `[Obsolete]` in favour of the metrics above.

## Warm-up and Clear

```csharp
pool.PreWarm(10);
```

`PreWarm(count)` creates objects in advance. They do not count as active.

```csharp
pool.Clear();
```

`Clear()` empties the pools and resets the metrics. It is **not thread-safe**: call it only when no other thread is using the pool (for example between integration tests or on shutdown).

## Common pitfalls

**Do not keep `.Value` after the `using` block.** The object is back in the pool and can be handed to someone else.

```csharp
StringBuilder leaked;
using (var sb = pool.Get())
{
    leaked = sb.Value;
}
leaked.Append("data");
```

**Do not copy `PooledObject<T>`.** It is a struct: each copy would return the same object, so keep a single handle and dispose it once. Disposing the same variable twice is safe.

**Do not return objects that did not come from the pool.** `Return()` does not check where an object came from.

**Do not use `.Value` after dispose.** It throws `ObjectDisposedException`.

## Building and testing

```bash
dotnet test -c Release
```

## Contributing

1. Fork the repository and create a feature branch.
2. Add tests for new behaviour.
3. Run `dotnet test -c Release` before opening a pull request.
4. Update this README if you change the public API.

## License

MIT. See [LICENSE](LICENSE).