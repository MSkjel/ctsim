using System;
using System.Collections.Generic;
using CicodeSim.Page;
using CicodeSim.Tests.Page;
using CicodeSim.Tests.World;
using CicodeSim.Values;
using CicodeSim.Vm;
using CicodeSim.World.Display;
using Xunit;

namespace CicodeSim.Tests.Builtins
{
    /// <summary>TaskNew / TaskNewEx modes 1 (the task ends when the page changes) and 2 (when the
    /// window is freed), with the page animator and with the headless page controller.</summary>
    [Collection("World")]
    public class TaskModeTests : DataTestBase
    {
        /// <summary>Loop(): Count_Long = Count_Long + 1; Sleep(1); forever.</summary>
        private static void Loop(ProgramBuilder pb)
        {
            var f = pb.Function("Loop").Begin();
            for (int i = 0; i < 20; i++)
                f.Load("Count_Long")
                    .ConstInt(1)
                    .Op("Add")
                    .Store("Count_Long")
                    .ConstInt(1)
                    .Func("Sleep", 1)
                    .Op("Pop");
            f.Ret().End();
            Ret(pb, "Start0", "TaskNew", "Loop", "", 0);
            Ret(pb, "Start1", "TaskNew", "Loop", "", 1);
            Ret(pb, "Start2", "TaskNew", "Loop", "", 2);
            Ret(pb, "StartEx", "TaskNewEx", "Loop", "", 1, -1);
        }

        private static CicodeTask Start(Animator a, string fn, int window)
        {
            var t = a.Vm.TaskForCall(fn, Array.Empty<Value>(), true);
            TaskContext.Set(t, window, -1);
            a.Vm.Run(t);
            int hnd = (int)t.Result!.Value.I;
            Assert.True(hnd >= 0, fn);
            return a.Scheduler.Tasks[hnd];
        }

        private static bool Open(Animator a, string page, int window) =>
            a.Open(page, window, compiled: new PageFixture(page).Build()) == 0;

        [Fact]
        public void ATaskEndsWithThePageOrTheWindowOfItsMode()
        {
            var w = WorldFixture.MakeWorld(Tmp.Path);
            var pb = new ProgramBuilder();
            Loop(pb);
            var a = new Animator(w, pb.Build());
            Assert.True(Open(a, "PageA", 0));
            var free = Start(a, "Start0", 0);
            var page = Start(a, "Start1", 0);
            var window = Start(a, "Start2", 0);
            var pageEx = Start(a, "StartEx", 0);
            a.RunFor(1.5);
            Assert.False(free.Done || page.Done || window.Done || pageEx.Done);
            Assert.True(Open(a, "PageB", 0));
            Assert.True(page.Done && pageEx.Done, "mode 1 ends when the page changes");
            Assert.Equal("page closed", page.HaltReason);
            Assert.False(free.Done || window.Done);
            a.FreeWindow(0);
            Assert.True(window.Done, "mode 2 ends when the window is freed");
            Assert.False(free.Done);
        }

        [Fact]
        public void TheHeadlessPagesEndTasksToo()
        {
            var s = MakeData(build: Loop);
            foreach (string p in new[] { "PageA", "PageB" })
                Assert.True(s.W.Display != null, p);
            var host = new Pages();
            s.W.Display!.Host = host;
            CicodeTask In(int window, string fn, int mode)
            {
                var b = CicodeSim.Compiled.Func0Table.Default.Lookup(fn)!;
                var t = new CicodeTask(s.Run.Vm, "test", false);
                TaskContext.Set(t, window, -1);
                var r = s.Run.Vm.Builtins!.Call(
                    b.Index,
                    t,
                    ArgList.Of(CicodeVm.ValueOf("Loop"), CicodeVm.ValueOf(""), CicodeVm.ValueOf(mode))
                );
                return s.Run.Scheduler.Tasks[(int)r.I];
            }
            Assert.Equal(0, Call(s, "_PageDisplay", "PageA").I);
            Assert.Equal(1, Call(s, "WinNew", "PageA").I);
            var page = In(1, "TaskNew", 1);
            var window = In(1, "TaskNew", 2);
            var main = In(0, "TaskNew", 1);
            Assert.Equal(1, Call(s, "WinSelect", 0).I); // (the new window was the current one)
            Assert.Equal(0, Call(s, "_PageDisplay", "PageB").I); // window 0's page
            Assert.True(main.Done);
            Assert.False(page.Done || window.Done);
            var sel = new CicodeTask(s.Run.Vm, "free", false);
            TaskContext.Set(sel, 1, -1);
            var free = CicodeSim.Compiled.Func0Table.Default.Lookup("WinFree")!;
            s.Run.Vm.Builtins!.Call(free.Index, sel, ArgList.Of());
            Assert.True(page.Done && window.Done);
        }

        [Fact]
        public void TasksStartedTogetherKeepEachOthersChanges()
        {
            // both read the variable, work for a while and write it: the second starts where the
            // first left it, as the runtime's does
            var s = MakeData(build: pb =>
            {
                var f = pb.Function("Add").Begin().Load("Count_Long");
                for (int i = 0; i < 3000; i++)
                    f.ConstInt(1).Op("Pop");
                f.ConstInt(1).Op("Add").Store("Count_Long").Ret().End();
                pb.Function("Both")
                    .Begin()
                    .ConstStr("Add")
                    .ConstStr("")
                    .ConstInt(0)
                    .Func("TaskNew", 3)
                    .Op("Pop")
                    .ConstStr("Add")
                    .ConstStr("")
                    .ConstInt(0)
                    .Func("TaskNew", 3)
                    .Op("Pop")
                    .Ret()
                    .End();
            });
            s.Call("Both");
            s.Run.Scheduler.Run();
            Assert.Equal(2, s.W.Tags.Get("Count_Long").I);
        }

        [Fact]
        public void ATaskThatChangesItsOwnPageFinishesTheChangeFirst()
        {
            var s = MakeData(build: pb =>
            {
                pb.Function("Go")
                    .Begin()
                    .ConstStr("PageB")
                    .Func("_PageDisplay", 1)
                    .Op("Pop")
                    .ConstInt(7)
                    .Store("Count_Long")
                    .Ret()
                    .End();
                Ret(pb, "Start", "TaskNew", "Go", "", 1);
            });
            s.W.Display!.Host = new Pages();
            var started = new List<CicodeTask>();
            s.Run.Scheduler.TaskAdded += task =>
            {
                if (task.Func?.Name == "Go")
                    started.Add(task);
            };
            Assert.Equal(0, Call(s, "_PageDisplay", "PageA").I);
            Assert.True(s.Result("Start").I > 0); // its first turn runs inside the call
            var t = Assert.Single(started);
            Assert.True(t.Done);
            Assert.Equal("page closed", t.HaltReason);
            Assert.Equal("PageB", s.W.Display.OpenWindow(0)!.Page!.Name);
            Assert.Equal(0, s.W.Tags.Get("Count_Long").I); // no statement after the change
        }

        private sealed class Pages : IDisplayHost
        {
            public PageRecord? FindPage(string name, string cluster) =>
                new PageRecord { Name = name, Title = name };

            public PageDrawing? LoadDrawing(PageRecord page) => null;

            public void Shown(int window, PageInstance page) { }

            public void DisplayOutput(int window, int an, string kind, string text) { }

            public void WindowChanged(Window w) { }
        }
    }
}
