namespace VitaQ
{
    public struct PooledObject<T> : IDisposable where T : class
    {
        private T? _item;
        private readonly Action<T>? _returnAction;

        public PooledObject(T? item, Action<T> returnAction)
        {
            _item = item;
            _returnAction = returnAction;
        }

        public readonly T Value =>
            _item ?? throw new ObjectDisposedException(nameof(PooledObject<T>), "Object was already returned to the pool.");

        public void Dispose()
        {
            var item = _item;
            if (item is null) return;

            _item = null;
            _returnAction!(item);
        }
    }
}