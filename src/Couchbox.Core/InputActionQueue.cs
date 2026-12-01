namespace Couchbox.Core;

public sealed class InputActionQueue
{
    private readonly Queue<string> _items = new();
    private int _consumed;

    public void Enqueue(string action) => Enqueue(null, action);

    public void Enqueue(string? source, string action)
    {
        var item = string.IsNullOrEmpty(source) ? action : source + ":" + action;
        lock (_items)
        {
            _items.Enqueue(item);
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

    public int Consumed
    {
        get
        {
            lock (_items)
            {
                return _consumed;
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
            _consumed += copy.Length;
            _items.Clear();
            return copy;
        }
    }
}
