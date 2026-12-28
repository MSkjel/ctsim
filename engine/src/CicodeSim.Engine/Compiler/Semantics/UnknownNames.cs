using System;
using System.Collections.Generic;
using CicodeSim.Compiler.Syntax;

namespace CicodeSim.Compiler.Semantics
{
    /// <summary>Names a check knows nothing of: they are of any type, and nothing is wrong with them.
    /// In a library element's field those the inputs of its genie make (the caller wrote one in
    /// place of each %Name%, 'Gp___PV' for '%Tag%_PV'); in a Cicode file those another file
    /// declares where it does not compile.</summary>
    public sealed class UnknownNames
    {
        public static readonly UnknownNames None = new UnknownNames(Array.Empty<string>());

        private readonly HashSet<string> _names = new HashSet<string>(StringComparer.Ordinal);

        public UnknownNames(IEnumerable<string> names)
        {
            foreach (string n in names)
                if (n.Length > 0)
                    _names.Add(Lexer.NameKey(n));
        }

        public bool Any => _names.Count > 0;

        /// <summary><paramref name="name"/> is one, or a part of it ('Gp____.Run').</summary>
        public bool Make(string name)
        {
            if (!Any)
                return false;
            foreach (string part in Lexer.NameKey(name).Split('.'))
                if (_names.Contains(part))
                    return true;
            return false;
        }

        /// <summary>A fixed text has one in it.</summary>
        public bool In(string text)
        {
            foreach (string n in _names)
                if (text.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            return false;
        }

        /// <summary>The text has one at <paramref name="pos"/>.</summary>
        public bool At(string text, int pos)
        {
            foreach (string n in _names)
                if (
                    pos >= 0
                    && string.Compare(text, pos, n, 0, n.Length, StringComparison.OrdinalIgnoreCase) == 0
                )
                    return true;
            return false;
        }
    }
}
