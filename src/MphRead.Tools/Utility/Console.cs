using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MphRead
{
    internal static class ConsoleSetup
    {
        [DllImport("kernel32.dll")]
        private static extern bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

        [DllImport("kernel32.dll")]
        private static extern bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(int nStdHandle);

        [DllImport("kernel32.dll")]
        public static extern uint GetLastError();

        public static void Run()
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
            SkipWatch.Start();
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                IntPtr iStdOut = GetStdHandle(-11);
                GetConsoleMode(iStdOut, out uint outConsoleMode);
                outConsoleMode |= 4;
                SetConsoleMode(iStdOut, outConsoleMode);
            }
        }
    }

    // A check that couldn't run is not a pass (owner 2026-12-27): when any tool prints a line starting "SKIP " or "[SKIP]",
    // the run ends with NOT A FULL PASS and, if it would have been 0, exit code 3.
    internal sealed class SkipWatch : TextWriter
    {
        private readonly TextWriter _out;
        private readonly StringBuilder _line = new();
        private int _skips;

        private SkipWatch(TextWriter to) => _out = to;

        public static void Start()
        {
            var watch = new SkipWatch(Console.Out);
            Console.SetOut(watch);
            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                if (watch._skips == 0) return;
                watch._out.WriteLine($"NOT A FULL PASS: {watch._skips} part(s) skipped (SKIP above)");
                watch._out.Flush();
                if (Environment.ExitCode == 0) Environment.ExitCode = 3;
            };
        }

        public override Encoding Encoding => _out.Encoding;
        public override void Flush() => _out.Flush();

        public override void Write(char value)
        {
            _out.Write(value);
            Look(value);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            _out.Write(buffer, index, count);
            for (int i = 0; i < count; i++) Look(buffer[index + i]);
        }

        public override void Write(string? value)
        {
            if (value == null) return;
            _out.Write(value);
            foreach (char c in value) Look(c);
        }

        public override void WriteLine(string? value) => Write(value + NewLine);

        // the line's first characters are enough
        private void Look(char c)
        {
            lock (_line)
            {
                if (c == '\n')
                {
                    string start = _line.ToString().TrimStart();
                    if (start.StartsWith("SKIP ", StringComparison.Ordinal) || start.StartsWith("[SKIP]", StringComparison.Ordinal)) _skips++;
                    _line.Clear();
                }
                else if (_line.Length < 24) _line.Append(c);
            }
        }
    }
}
