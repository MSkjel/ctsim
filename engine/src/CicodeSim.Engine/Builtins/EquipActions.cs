using System;
using System.Collections.Generic;
using CicodeSim.Project;
using CicodeSim.Values;
using CicodeSim.Vm;
using CProgram = CicodeSim.Compiled.Program;

namespace CicodeSim.Builtins
{
    /// <summary>The report server's equipment states: a look each second, each action a task.</summary>
    internal static class EquipActions
    {
        /// <summary>Start them (once a simulation). Nothing runs without a report server or
        /// scheduled equipment.</summary>
        public static void Start(SimHost h, CicodeVm vm)
        {
            var w = h.World;
            if (
                w == null
                || vm.Scheduler == null
                || w.Equipment.States.Run != null
                || !w.Equipment.States.Any
                || !Servers.All(h).Exists(s => s.Type == "Report")
            )
                return;
            var known = new Dictionary<string, (byte[] Code, CProgram Program)?>(StringComparer.Ordinal);
            w.Equipment.States.Run = (e, action) =>
            {
                if (!known.TryGetValue(action, out var code))
                {
                    code = known[action] = Reports.Statements(h, action, out string? error);
                    if (code == null)
                        h.Log?.Invoke(
                            "equipment "
                                + e.Name
                                + ": "
                                + CitectText.Quote(action)
                                + " does not compile: "
                                + error
                        );
                }
                if (code == null)
                    return;
                var t = vm.TaskForBlock(code.Value.Code, code.Value.Program, false, "Equipment " + e.Name);
                if (e.Cluster.Length > 0)
                    t.Data["cluster"] = e.Cluster;
                try
                {
                    vm.Scheduler.Add(t);
                }
                catch (HardwareError x)
                {
                    h.Log?.Invoke("equipment " + e.Name + ": " + x.Message);
                }
            };
            w.Clock.Every(1.0, () => w.Equipment.States.Pass(w.Clock.Unix()), label: "equipment states");
        }
    }
}
