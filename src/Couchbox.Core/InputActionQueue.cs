namespace Couchbox.Core;

public sealed class InputActionQueue
{
    private readonly Queue<string> _items = new();

    public void Enqueue(string action)
    {
        lock (_items)
        {
            _items.Enqueue(action);
            while (_items.Count > 32)
            {
                _items.Dequeue();
            }
        }
    }

    public int Pending
    {
        get
        {
            lock (_items)
            {
                return _items.Count;
            }
        }
    }

    public IReadOnlyList<string> Drain()
    {
        lock (_items)
        {
            if (_items.Count == 0)
            {
                return [];
            }

            var copy = _items.ToArray();
            _items.Clear();
            return copy;
        }
    }
}
