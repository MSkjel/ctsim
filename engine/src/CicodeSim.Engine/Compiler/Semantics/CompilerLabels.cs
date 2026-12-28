using System;
using System.Collections.Generic;
using System.Globalization;
using CicodeSim.Compiler.Syntax;
using CicodeSim.Project;
using CicodeSim.Values;

namespace CicodeSim.Compiler.Semantics
{
    public sealed partial class CompileUnit
    {
        /// <summary>E2001, a tag the compiler does not find; E2005, a field its table does not have.</summary>
        private const int TagNotFound = 2001,
            FieldNotFound = 2005;

        /// <summary>The time __TIME__ and __DATE__ give (local).</summary>
        public DateTime CompiledAt = DateTime.Now;

        private readonly Dictionary<string, Dictionary<string, string>?> _tagFields = new Dictionary<
            string,
            Dictionary<string, string>?
        >(StringComparer.Ordinal);

        /// <summary>The text a compiler label ($n) is replaced with, as CtCmp32 writes it, in
        /// <paramref name="file"/>. A tag that <paramref name="inputs"/> make is taken to be there.
        /// <paramref name="error"/> = the code of what it reports, 0 = none.</summary>
        internal string LabelText(Intrinsic it, string file, UnknownNames inputs, out int error)
        {
            error = 0;
            string Arg(int i) => i < it.Args.Count ? CitectText.Trim(it.Args[i]) : "";
            switch (it.Code)
            {
                case 0:
                    return CompiledAt.ToString("'\"'HH':'mm':'ss'\"'", CultureInfo.InvariantCulture);
                case 1:
                    return CompiledAt.ToString("'\"'dd':'MM':'yy'\"'", CultureInfo.InvariantCulture);
                case 2:
                    return "\"" + file + "\"";
                case 3:
                    return it.Line.ToString(CultureInfo.InvariantCulture);
                case 4:
                case 6:
                    return "no supported"; // the compiler's own words: it has no such value
                case 5:
                    return "0";
                case 7:
                case 8:
                case 10:
                case 11:
                {
                    string value = TagField(Unquoted(Arg(0)), Unquoted(Arg(1)), out error);
                    if (error != 0 && it.Code >= 10)
                    {
                        error = 0;
                        value = Arg(2);
                    }
                    return it.Code == 8 || it.Code == 11 ? "\"" + value + "\"" : value;
                }
                case 15:
                {
                    // '?TYPE name?' gives '?name?'
                    string tag = Arg(0);
                    int space = tag.LastIndexOf(' ');
                    if (tag.Length > 2 && tag[0] == '?' && tag[tag.Length - 1] == '?' && space > 0)
                        tag = "?" + tag.Substring(space + 1);
                    return "\"" + tag + "\"";
                }
                case 16:
                {
                    string tag = Arg(0);
                    int open = tag.IndexOf('[');
                    if (open < 0)
                        return "-1";
                    int close = tag.IndexOf(']', open);
                    return tag.Substring(open + 1, (close < 0 ? tag.Length : close) - open - 1);
                }
            }
            return IfdefCodes.Contains(it.Code)
                ? IfdefText(it.Code, Unquoted(Arg(0)), Arg(1), Arg(2), inputs)
                : "";
        }

        /// <summary>IFDEF and its alarm variants: the second argument when the tag is defined, else the
        /// third, without its quotes ('IFDEF("x",,"0") + 1' is '0 + 1', "" is nothing); the tag itself
        /// when that is left empty. A tag's '.Item' is no tag. The variants look in every alarm
        /// table.</summary>
        private string IfdefText(int code, string tag, string yes, string no, UnknownNames inputs)
        {
            int index = tag.IndexOf('[');
            string name = index > 0 ? tag.Substring(0, index) : tag;
            bool defined =
                name.Length > 0
                && (
                    inputs.Make(name)
                    || (
                        code == 9
                            ? TagDefined(name, whole: true).defined
                            : Tags.ContainsKey("!" + Lexer.NameKey(name))
                    )
                );
            string pick = defined ? yes : no;
            return pick.Length > 0 ? Unquoted(pick) : tag;
        }

        private static string Unquoted(string s) =>
            s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"' ? s.Substring(1, s.Length - 2) : s;

        /// <summary>A field of a variable tag's record, or of a local variable's.</summary>
        private string TagField(string tag, string field, out int error)
        {
            string key = Lexer.NameKey(tag);
            error = 0;
            Dictionary<string, string>? values;
            lock (_tagFields)
                values = TagFields(CitectText.Upper(field));
            if (values != null && values.TryGetValue(key, out string? v))
                return v;
            error = Tags.ContainsKey(key) || Locvars.ContainsKey(key) ? FieldNotFound : TagNotFound;
            return "";
        }

        /// <summary>One column of the tag tables by tag (name key, the first record of a name), null
        /// when no table has it.</summary>
        private Dictionary<string, string>? TagFields(string field)
        {
            if (_tagFields.TryGetValue(field, out var known))
                return known;
            Dictionary<string, string>? o = null;
            void Add(string table, string column)
            {
                foreach (var p in Projects)
                {
                    string? path = string.IsNullOrEmpty(p.Folder) ? null : Unit0.Find(p.Folder!, table);
                    if (path == null || Array.IndexOf(Dbf.FieldNames(path), column) < 0)
                        continue;
                    o ??= new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var r in Unit0.Rows(path, new[] { "NAME", column }))
                    {
                        string k = Lexer.NameKey(CitectText.Trim(r[0]));
                        if (k.Length > 0 && !o.ContainsKey(k))
                            o[k] = CitectText.Trim(r[1]);
                    }
                }
            }
            if (UseTags)
            {
                Add("variable.dbf", field);
                Add(
                    "locvar.dbf",
                    field switch
                    {
                        "RAW_ZERO" or "ENG_ZERO" => "ZERO",
                        "RAW_FULL" or "ENG_FULL" => "FULL",
                        _ => field,
                    }
                );
            }
            return _tagFields[field] = o;
        }
    }
}
