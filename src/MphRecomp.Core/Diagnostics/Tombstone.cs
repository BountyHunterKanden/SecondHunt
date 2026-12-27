using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

// Android's record of a native crash, read for a crash report (owner 2026-12-10 "build all five", item b). Since Android
// 12, ApplicationExitInfo.getTraceInputStream() gives a REASON_CRASH_NATIVE exit's tombstone as a protobuf (AOSP
// system/core/debuggerd/proto/tombstone.proto); this reads the few fields a report needs -- the signal and its fault
// address, the abort message, the causes, the crashing thread's name and backtrace (each frame's library and function),
// and the process's last log lines -- and skips everything else. A field this doesn't know is skipped by its wire type,
// so a newer Android's extra fields change nothing. No protobuf library: the format is a few lines to walk.
namespace MphRecomp.Diagnostics
{
    public static class Tombstone
    {
        public sealed class Frame
        {
            public ulong RelPc, Pc, FunctionOffset;
            public string FunctionName = "", FileName = "", BuildId = "";
        }

        public sealed class Thread
        {
            public int Id;
            public string Name = "";
            public List<Frame> Frames = new();
            public List<string> Notes = new();
        }

        public sealed class Info
        {
            public int Pid, Tid;
            public string Timestamp = "", AbortMessage = "", SignalName = "", CodeName = "";
            public int SignalNumber, Code;
            public bool HasFault;
            public ulong FaultAddress;
            public List<string> Causes = new();
            public Dictionary<int, Thread> Threads = new();
            public List<string> Logs = new(); // "tag: message", oldest first
            public List<string> CommandLine = new();
        }

        // throws FormatException on a broken message
        public static Info Read(byte[] pb)
        {
            var t = new Info();
            var r = new Reader(pb, 0, pb.Length);
            while (r.More)
            {
                (int field, int wire) = r.Key();
                switch (field)
                {
                case 4 when wire == 2: t.Timestamp = r.String(); break;
                case 5 when wire == 0: t.Pid = (int)r.Varint(); break;
                case 6 when wire == 0: t.Tid = (int)r.Varint(); break;
                case 9 when wire == 2: t.CommandLine.Add(r.String()); break;
                case 10 when wire == 2: ReadSignal(r.Sub(), t); break;
                case 14 when wire == 2: t.AbortMessage = r.String(); break;
                case 15 when wire == 2: ReadCause(r.Sub(), t); break;
                case 16 when wire == 2: ReadThreadEntry(r.Sub(), t); break;
                case 18 when wire == 2: ReadLogBuffer(r.Sub(), t); break;
                default: r.Skip(wire); break;
                }
            }
            return t;
        }

        static void ReadSignal(Reader r, Info t)
        {
            while (r.More)
            {
                (int field, int wire) = r.Key();
                switch (field)
                {
                case 1 when wire == 0: t.SignalNumber = (int)r.Varint(); break;
                case 2 when wire == 2: t.SignalName = r.String(); break;
                case 3 when wire == 0: t.Code = (int)r.Varint(); break;
                case 4 when wire == 2: t.CodeName = r.String(); break;
                case 8 when wire == 0: t.HasFault = r.Varint() != 0; break;
                case 9 when wire == 0: t.FaultAddress = r.Varint(); break;
                default: r.Skip(wire); break;
                }
            }
        }

        static void ReadCause(Reader r, Info t)
        {
            while (r.More)
            {
                (int field, int wire) = r.Key();
                if (field == 1 && wire == 2) t.Causes.Add(r.String());
                else r.Skip(wire);
            }
        }

        // map<uint32, Thread>: each entry a message of key (1) and value (2)
        static void ReadThreadEntry(Reader r, Info t)
        {
            int key = -1;
            Thread? th = null;
            while (r.More)
            {
                (int field, int wire) = r.Key();
                if (field == 1 && wire == 0) key = (int)r.Varint();
                else if (field == 2 && wire == 2) th = ReadThread(r.Sub());
                else r.Skip(wire);
            }
            if (th != null) t.Threads[key >= 0 ? key : th.Id] = th;
        }

        static Thread ReadThread(Reader r)
        {
            var th = new Thread();
            while (r.More)
            {
                (int field, int wire) = r.Key();
                switch (field)
                {
                case 1 when wire == 0: th.Id = (int)r.Varint(); break;
                case 2 when wire == 2: th.Name = r.String(); break;
                case 4 when wire == 2: th.Frames.Add(ReadFrame(r.Sub())); break;
                case 7 when wire == 2: th.Notes.Add(r.String()); break;
                default: r.Skip(wire); break;
                }
            }
            return th;
        }

        static Frame ReadFrame(Reader r)
        {
            var f = new Frame();
            while (r.More)
            {
                (int field, int wire) = r.Key();
                switch (field)
                {
                case 1 when wire == 0: f.RelPc = r.Varint(); break;
                case 2 when wire == 0: f.Pc = r.Varint(); break;
                case 4 when wire == 2: f.FunctionName = r.String(); break;
                case 5 when wire == 0: f.FunctionOffset = r.Varint(); break;
                case 6 when wire == 2: f.FileName = r.String(); break;
                case 8 when wire == 2: f.BuildId = r.String(); break;
                default: r.Skip(wire); break;
                }
            }
            return f;
        }

        static void ReadLogBuffer(Reader r, Info t)
        {
            while (r.More)
            {
                (int field, int wire) = r.Key();
                if (field == 2 && wire == 2)
                {
                    Reader m = r.Sub();
                    string time = "", tag = "", message = "";
                    while (m.More)
                    {
                        (int f2, int w2) = m.Key();
                        if (f2 == 1 && w2 == 2) time = m.String();
                        else if (f2 == 5 && w2 == 2) tag = m.String();
                        else if (f2 == 6 && w2 == 2) message = m.String();
                        else m.Skip(w2);
                    }
                    t.Logs.Add($"{time} {tag}: {message.TrimEnd('\n')}");
                }
                else r.Skip(wire);
            }
        }

        // the report's lines: signal, fault, abort message, causes, the crashing thread's backtrace, its last log lines
        public static string Describe(byte[] pb, int maxFrames = 48, int maxLogs = 40)
        {
            Info t;
            try
            {
                t = Read(pb);
            }
            catch (FormatException ex)
            {
                return $"(the native crash record couldn't be read: {ex.Message}; {pb.Length:N0} bytes)\n";
            }
            var sb = new StringBuilder();
            string signal = t.SignalName.Length > 0 ? $"{t.SignalName} ({t.SignalNumber})" : $"signal {t.SignalNumber}";
            string code = t.CodeName.Length > 0 ? $"{t.CodeName} ({t.Code})" : $"code {t.Code}";
            sb.Append($"signal: {signal}, {code}");
            if (t.HasFault) sb.Append(", fault address 0x").Append(t.FaultAddress.ToString("x", CultureInfo.InvariantCulture));
            sb.Append('\n');
            if (t.AbortMessage.Length > 0) sb.Append("abort message: ").Append(t.AbortMessage.TrimEnd('\n')).Append('\n');
            foreach (string c in t.Causes) sb.Append("cause: ").Append(c).Append('\n');
            if (t.Timestamp.Length > 0) sb.Append("time: ").Append(t.Timestamp).Append(", pid ").Append(t.Pid).Append(", tid ").Append(t.Tid).Append('\n');
            if (t.Threads.TryGetValue(t.Tid, out Thread? th))
            {
                sb.Append($"crashing thread: \"{th.Name}\" (tid {th.Id}), {th.Frames.Count} frames\n");
                foreach (string note in th.Notes) sb.Append("  note: ").Append(note).Append('\n');
                for (int i = 0; i < th.Frames.Count && i < maxFrames; i++)
                {
                    Frame f = th.Frames[i];
                    sb.Append("  #").Append(i.ToString("00", CultureInfo.InvariantCulture))
                        .Append(" pc ").Append(f.RelPc.ToString("x8", CultureInfo.InvariantCulture))
                        .Append("  ").Append(f.FileName.Length > 0 ? f.FileName : "(unknown file)");
                    if (f.FunctionName.Length > 0)
                    {
                        sb.Append(" (").Append(f.FunctionName).Append('+').Append(f.FunctionOffset.ToString(CultureInfo.InvariantCulture)).Append(')');
                    }
                    if (f.BuildId.Length > 0) sb.Append(" (BuildId: ").Append(f.BuildId).Append(')');
                    sb.Append('\n');
                }
                if (th.Frames.Count > maxFrames) sb.Append($"  ... {th.Frames.Count - maxFrames} more frames\n");
            }
            else
            {
                sb.Append($"(the crashing thread {t.Tid} isn't in the record; {t.Threads.Count} threads are)\n");
            }
            if (t.Logs.Count > 0)
            {
                sb.Append($"the process's last log lines in the record ({Math.Min(maxLogs, t.Logs.Count)} of {t.Logs.Count}):\n");
                for (int i = Math.Max(0, t.Logs.Count - maxLogs); i < t.Logs.Count; i++) sb.Append("  ").Append(t.Logs[i]).Append('\n');
            }
            return sb.ToString();
        }

        // protobuf's wire format: varints, 64-bit, length-delimited, 32-bit (groups aren't used by tombstone.proto)
        sealed class Reader
        {
            readonly byte[] _b;
            int _pos;
            readonly int _end;

            public Reader(byte[] b, int start, int end) { _b = b; _pos = start; _end = end; }

            public bool More => _pos < _end;

            public (int Field, int Wire) Key()
            {
                ulong k = Varint();
                return ((int)(k >> 3), (int)(k & 7));
            }

            public ulong Varint()
            {
                ulong v = 0;
                for (int shift = 0; shift < 64; shift += 7)
                {
                    if (_pos >= _end) throw new FormatException("varint past the end");
                    byte b = _b[_pos++];
                    v |= (ulong)(b & 0x7f) << shift;
                    if ((b & 0x80) == 0) return v;
                }
                throw new FormatException("varint too long");
            }

            int Length()
            {
                ulong n = Varint();
                if (n > (ulong)(_end - _pos)) throw new FormatException("length past the end");
                return (int)n;
            }

            public Reader Sub()
            {
                int n = Length();
                var sub = new Reader(_b, _pos, _pos + n);
                _pos += n;
                return sub;
            }

            public string String()
            {
                int n = Length();
                string s = Encoding.UTF8.GetString(_b, _pos, n);
                _pos += n;
                return s;
            }

            public void Skip(int wire)
            {
                switch (wire)
                {
                case 0: Varint(); break;
                case 1: Advance(8); break;
                case 2: Advance(Length()); break;
                case 5: Advance(4); break;
                default: throw new FormatException("wire type " + wire);
                }
            }

            void Advance(int n)
            {
                if (n > _end - _pos) throw new FormatException("field past the end");
                _pos += n;
            }
        }
    }
}
