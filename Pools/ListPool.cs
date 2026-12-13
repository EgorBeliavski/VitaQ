using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace VitaQ
{
    public class ListPool<T> : IAdvanced<List<T>>, ISafePool<List<T>>
    {
        private readonly Meter _meter = new("VitaQ", "1.1.0");

        private readonly int _localmaxSize = 5;
        private readonly int _maxSize = 100;

        private readonly ConcurrentQueue<List<T>> _pool = new();

        private readonly ThreadLocal<Queue<List<T>>> _localpool =
            new(() => new Queue<List<T>>(), trackAllValues: true);

        private readonly Action<List<T>> _returnAction;

        private int _active;
        private int _hits;
        private int _misses;

        public ListPool()
        {
            _returnAction = Return;

            _meter.CreateObservableGauge("app.state.active", () => Volatile.Read(ref _active));
            _meter.CreateObservableGauge("app.state.hits", () => Volatile.Read(ref _hits));
            _meter.CreateObservableGauge("app.state.misses", () => Volatile.Read(ref _misses));
        }

        [Obsolete("Use OpenTelemetry metrics 'app.state.active' instead.")]
        public int ActiveCount => Volatile.Read(ref _active);

        [Obsolete("Use OpenTelemetry metrics 'app.state.hits' instead.")]
        public int Hits => Volatile.Read(ref _hits);

        [Obsolete("Use OpenTelemetry metrics 'app.state.misses' instead.")]
        public int Misses => Volatile.Read(ref _misses);

        public PooledObject<List<T>> Get()
        {
            return new PooledObject<List<T>>(Borrow(), _returnAction);
        }

        public List<T> Borrow()
        {
            var local = _localpool.Value!;

            if (local.Count > 0)
            {
                Interlocked.Increment(ref _hits);
                Interlocked.Increment(ref _active);
                return local.Dequeue();
            }

            if (_pool.TryDequeue(out var item))
            {
                Interlocked.Increment(ref _hits);
                Interlocked.Increment(ref _active);
                return item;
            }

            Interlocked.Increment(ref _misses);
            Interlocked.Increment(ref _active);
            return new List<T>();
        }

        public void Return(List<T> item)
        {
            if (item == null) return;

            Interlocked.Decrement(ref _active);

            item.Clear();
            Store(item);
        }

        private void Store(List<T> item)
        {
            var local = _localpool.Value!;

            if (local.Count < _localmaxSize)
            {
                local.Enqueue(item);
                return;
            }

            if (_pool.Count < _maxSize)
            {
                _pool.Enqueue(item);
            }
        }

        public void PreWarm(int count)
        {
            for (int i = 0; i < count; i++)
            {

                Store(new List<T>());
            }
        }

        public void Clear()
        {
            foreach (var item in _localpool.Values)
            {
                item.Clear();
            }
            while (_pool.TryDequeue(out _)) { }

            Interlocked.Exchange(ref _active, 0);
            Interlocked.Exchange(ref _hits, 0);
            Interlocked.Exchange(ref _misses, 0);
        }
    }
}