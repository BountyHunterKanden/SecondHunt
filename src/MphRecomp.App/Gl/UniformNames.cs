using System.Collections.Generic;

namespace MphRecomp.App.Gl;

// A drawer's uniform locations by program and name (the bodies, suits, gun and ice shells ask hundreds of times a frame).
// A map per program with the plain name as its key, and the last program's map at hand: the (program, name) pair these
// used as a dictionary key is a generic value type, which Android's ahead-of-time code may box on every lookup
// (12-23, the match GC hitches).
internal sealed class UniformNames
{
    readonly Dictionary<int, Dictionary<string, int>> _programs = new();
    Dictionary<string, int>? _last;
    int _lastProgram = -1;

    public int Get(int program, string name)
    {
        if (_last == null || program != _lastProgram)
        {
            if (!_programs.TryGetValue(program, out _last)) _programs[program] = _last = new Dictionary<string, int>();
            _lastProgram = program;
        }
        if (!_last.TryGetValue(name, out int location)) _last[name] = location = GLES30.GlGetUniformLocation(program, name);
        return location;
    }

    public void Clear()
    {
        _programs.Clear();
        _last = null;
        _lastProgram = -1;
    }
}
