namespace DsRailSim.Output;

public sealed class ConsoleUi
{
    private readonly object _gate = new();
    private readonly bool _interactive = !Console.IsOutputRedirected;
    private string _status = string.Empty;
    private DateTime _lastPlainStatus = DateTime.MinValue;

    public void Event(string simClock, string text)
    {
        lock (_gate)
        {
            ClearStatus();
            Console.ForegroundColor = ConsoleColor.DarkGray;
            Console.Write($"[{simClock}] ");
            Console.ResetColor();
            Console.WriteLine(text);
            DrawStatus();
        }
    }

    public void Status(string text)
    {
        lock (_gate)
        {
            _status = text;
            if (_interactive)
            {
                DrawStatus();
            }
            else if (DateTime.UtcNow - _lastPlainStatus > TimeSpan.FromSeconds(10))
            {
                _lastPlainStatus = DateTime.UtcNow;
                Console.WriteLine(text);
            }
        }
    }

    private void ClearStatus()
    {
        if (_interactive && _status.Length > 0)
        {
            Console.Write("\r" + new string(' ', Width()) + "\r");
        }
    }

    private void DrawStatus()
    {
        if (!_interactive || _status.Length == 0)
        {
            return;
        }

        int width = Width();
        string line = _status.Length >= width ? _status[..(width - 1)] : _status.PadRight(width - 1);
        Console.ForegroundColor = ConsoleColor.Cyan;
        Console.Write("\r" + line);
        Console.ResetColor();
    }

    private static int Width()
    {
        try
        {
            return Math.Max(40, Console.WindowWidth);
        }
        catch (IOException)
        {
            return 120;
        }
    }
}
