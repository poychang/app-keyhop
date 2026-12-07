using System.Collections.ObjectModel;
using System.Text;

namespace KeyHop.App.Models;

public sealed record LogLine(string Time, string Text, bool IsError)
{
    public bool IsNormal => !IsError;
}

// Mirrors Console output into the activity page. Lines stay in memory only and hold no input content.
public sealed partial class ActivityLog
{
    private const int MaximumLines = 500;
    private readonly Action<Action> _post;

    public ActivityLog(Action<Action> post)
    {
        _post = post;
    }

    public ObservableCollection<LogLine> Lines { get; } = [];

    public TextWriter CreateWriter(bool isError) => new LineWriter(this, isError);

    public void Add(string text, bool isError = false)
    {
        var line = new LogLine(DateTime.Now.ToString("HH:mm:ss"), text, isError);
        _post(() =>
        {
            Lines.Add(line);
            while (Lines.Count > MaximumLines)
                Lines.RemoveAt(0);
        });
    }

    public void Clear() => _post(Lines.Clear);

    public string Export() => string.Join(Environment.NewLine,
        Lines.Select(l => $"{l.Time} {(l.IsError ? "[錯誤] " : "")}{l.Text}"));

    private sealed partial class LineWriter(ActivityLog owner, bool isError) : TextWriter
    {
        private readonly StringBuilder _buffer = new();
        private readonly Lock _gate = new();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            string? line = null;
            lock (_gate)
            {
                if (value == '\n')
                {
                    line = _buffer.ToString().TrimEnd('\r');
                    _buffer.Clear();
                }
                else if (_buffer.Length < 2000)
                {
                    _buffer.Append(value);
                }
            }
            if (!string.IsNullOrWhiteSpace(line))
                owner.Add(line, isError);
        }

        public override void Write(string? value)
        {
            if (value is null)
                return;
            foreach (char c in value)
                Write(c);
        }

        public override void WriteLine(string? value)
        {
            Write(value);
            Write('\n');
        }
    }
}
