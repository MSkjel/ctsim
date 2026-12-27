using System;
using System.Collections.Generic;
using CicodeSim.Values;

namespace CicodeSim.Compiler.Semantics
{
    /// <summary>The alarm properties the compiler knows as tags ('Alarm.On'), and which alarms have
    /// them.</summary>
    internal static class AlarmProps
    {
        /// <summary>The kinds of alarm: with a delay, with limits, with neither; no property is known of
        /// the last.</summary>
        public const int Delayed = 1,
            Limits = 2,
            Plain = 3,
            None = 4;

        /// <summary>Added to the kind of an alarm that is also an Equipment.Item.</summary>
        public const int HasItem = 8;

        public static int KindOf(string table) =>
            table switch
            {
                "digalm.dbf" or "advalm.dbf" or "tsdig.dbf" or "dbptalm.dbf" => Delayed,
                "anaalm.dbf" or "tsana.dbf" => Limits,
                "argana.dbf" => None,
                _ => Plain,
            };

        private static readonly HashSet<string> LimitProps = Set(
            "devdelay deadband deviation highhigh high lowlow low hhdelay hdelay ldelay lldelay rate setpoint value dvl dvh r l h ll hh"
        );

        public static readonly Dictionary<string, int> Types = Build();

        public static bool Has(int kind, string property) =>
            kind != None
            && Types.ContainsKey(property)
            && (property == "delay" ? kind == Delayed : !LimitProps.Contains(property) || kind == Limits);

        private static HashSet<string> Set(string names) =>
            new HashSet<string>(names.Split(' '), StringComparer.Ordinal);

        private static Dictionary<string, int> Build()
        {
            var o = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (
                string p in "on ack category combreak disabled millisec ontime paging priority state time delay".Split(
                    ' '
                )
            )
                o[p] = Values.Types.Long;
            foreach (string p in LimitProps)
                o[p] = Values.Types.Long;
            foreach (string p in "name desc tag paginggroup".Split(' '))
                o[p] = Values.Types.String;
            for (int i = 1; i <= 8; i++)
                o["custom" + i] = Values.Types.String;
            return o;
        }
    }
}
