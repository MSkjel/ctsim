using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using CicodeSim.Compiler.Syntax;
using CicodeSim.Project;

namespace CicodeSim.Compiler.Semantics
{
    public sealed partial class CompileUnit
    {
        private bool _forCheck;

        /// <summary>Compile for a check: the bodies of every file, though the compiler stops at a
        /// declaration error before them, and in a file that is not broken nothing is said of what
        /// a broken one declares.</summary>
        public CompileUnit CompileForCheck()
        {
            _forCheck = true;
            return Compile(stop: false);
        }

        private static readonly Regex Declaration = new Regex(
            @"\bFUNCTION\s+(?<name>\w+)|\bGLOBAL\s+\w+\s+(?<name>\w+)(?:[^;\r\n]*?,\s*(?<name>\w+))*",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );

        /// <summary>The functions and GLOBAL variables of the broken files that the parser did not
        /// find (after a missing END or in a comment left open) or may have misread (an error at
        /// their declaration).</summary>
        private UnknownNames Lost()
        {
            var lost = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in Files)
            {
                if (!f.Broken)
                    continue;
                foreach (Match m in Declaration.Matches(f.Module.Text))
                foreach (Capture c in m.Groups["name"].Captures)
                    lost.Add(Lexer.NameKey(c.Value));
                var sure = new HashSet<string>(StringComparer.Ordinal);
                var items = f.Module.Items.FindAll(x => x is VarDecl || x is FunctionDef);
                foreach (var x in items)
                    sure.Add(NameOf(x));
                bool InBody(Diagnostic d) =>
                    items.Exists(x => x is FunctionDef fd && d.Pos > fd.Pos && d.Pos <= fd.EndPos);
                var atHeaders = f.Errors(1);
                atHeaders.AddRange(f.Module.Diagnostics.FindAll(d => d.IsError && !InBody(d)));
                foreach (var d in atHeaders)
                {
                    // (the declaration the error is in, or the one after it)
                    int next = items.FindIndex(x => x.Pos > d.Pos);
                    if (next >= 0)
                        sure.Remove(NameOf(items[next]));
                    if (next != 0 && items.Count > 0)
                        sure.Remove(NameOf(items[next > 0 ? next - 1 : items.Count - 1]));
                }
                lost.ExceptWith(sure);
            }
            return new UnknownNames(lost);

            static string NameOf(Node x) => Lexer.NameKey(x is VarDecl v ? v.Name : ((FunctionDef)x).Name);
        }

        /// <summary>The errors of one project's files, whatever the files of other projects hold:
        /// those of its first file that does not compile, as the compiler stops there.</summary>
        public List<Diagnostic> Errors(string project)
        {
            var o = new List<Diagnostic>();
            void Take(IEnumerable<Diagnostic> found)
            {
                foreach (var d in found)
                    if (d.IsError && d.Project == project)
                        o.Add(d);
            }
            Take(OrderDiags);
            if (StopsOrder(OrderDiags))
                return o;
            Take(Labels.Diagnostics);
            Take(LocvarDiags);
            // what other files miss follows from a file that cannot be read
            var reach = Reach(project);
            var unread = NotRead.FindAll(f => reach.Contains(f.Project.Name));
            var files = unread.Count > 0 ? unread : Files;
            files = files.FindAll(f => f.Project.Name == project);
            if ((files.Find(f => f.HasErrors(1)) ?? files.Find(f => f.HasErrors(2))) is SourceFile first)
            {
                Take(first.SortedPass(1));
                Take(first.SortedPass(2));
            }
            return o;
        }

        /// <summary>The first error of a project that <paramref name="project"/> includes, null when
        /// they all compile.</summary>
        public Diagnostic? IncludedError(string project)
        {
            var reach = Reach(project);
            foreach (var p in Projects)
                if (p.Name != project && reach.Contains(p.Name) && Errors(p.Name) is { Count: > 0 } errors)
                    return errors[0];
            return null;
        }

        /// <summary>The names of a project and of those it includes, directly or not.</summary>
        private HashSet<string> Reach(string project)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var todo = new Stack<string>(Always);
            todo.Push(project);
            while (todo.Count > 0)
            {
                string key = CitectText.Lower(CitectText.Trim(todo.Pop()));
                foreach (var p in Projects)
                    if (CitectText.Lower(p.Name) == key && names.Add(p.Name))
                        foreach (string row in p.IncludeRows())
                            todo.Push(row);
            }
            return names;
        }
    }
}
