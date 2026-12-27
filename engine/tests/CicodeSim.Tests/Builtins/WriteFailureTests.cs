using System;
using System.Linq;
using CicodeSim.Builtins;
using CicodeSim.Values;
using CicodeSim.Vm;
using CicodeSim.World;
using Xunit;

namespace CicodeSim.Tests.Builtins
{
    /// <summary>A tag write its server refuses: the statement goes on without an error, the writing
    /// client reads its own value until the write comes back, and then a hardware alarm names the
    /// tag and OnEvent type 23 runs.</summary>
    [Collection("World")]
    public class WriteFailureTests : BuiltinTestBase
    {
        /// <summary>Write(): tag = value; LocStr = the tag as read back; RETURN IsError().</summary>
        private static void Write(ProgramBuilder pb, string fn, string tag, double value)
        {
            pb.Function(fn, "", Types.Long)
                .Begin()
                .ConstReal(value)
                .Store(tag)
                .Load(tag)
                .Store("LocStr")
                .Func("IsError", 0)
                .RetValue()
                .End();
        }

        private static double Number(Value text) =>
            string.IsNullOrEmpty(text.S)
                ? 0.0
                : double.Parse(text.S!.Trim(), System.Globalization.CultureInfo.InvariantCulture);

        private static HardwareAlarm? Alarm(Sim s, int code) =>
            s.W.Alarms.HardwareAlarms.Find(x => x.Code == code);

        /// <summary>OnEvent type 23: Count_Long = Count_Long + 1; LocInt = IsError().</summary>
        private static void Handlers(ProgramBuilder pb)
        {
            pb.Function("OnHardware", "", Types.Long)
                .Begin()
                .Load("Count_Long")
                .ConstInt(1)
                .Op("Add")
                .Store("Count_Long")
                .Func("IsError", 0)
                .Store("LocInt")
                .ConstInt(0)
                .RetValue()
                .End();
            Ret(pb, "On", "OnEvent", 23, "OnHardware");
        }

        [Fact]
        public void ARefusedWriteIsALateHardwareAlarm()
        {
            var s = Make(pb =>
            {
                Handlers(pb);
                Write(pb, "High", "Tank1_Level", 150.0);
            });
            s.W.Tags.Set("Tank1_Level", 40.0);
            s.Result("On");
            var r = s.Call("High");
            Assert.Equal("stop", r.Outcome);
            Assert.Equal(0, r.Task.Result!.Value.I); // IsError() after the write
            Assert.Equal(150.0, Number(s.W.Tags.Get("LocStr"))); // [Code]WriteLocal
            Assert.Equal(40.0, s.W.Tags.Get("Tank1_Level").D); // the tag itself never changed
            Assert.Null(Alarm(s, 257)); // not inside the statement
            s.W.Clock.Advance(1);
            var hw = Alarm(s, 257);
            Assert.NotNull(hw);
            Assert.Equal(("Cicode", "Tank1_Level"), (hw!.Name, hw.ErrDesc));
            Assert.True(hw.St.On && !hw.St.Ack);
            Assert.Equal(1, s.W.Tags.Get("Count_Long").I); // OnEvent type 23
            Assert.Equal(0, s.W.Tags.Get("LocInt").I); // the error was no task's
            // the same alarm again: no second alarm and no second event
            s.Call("High");
            s.W.Clock.Advance(1);
            Assert.Single(s.W.Alarms.HardwareAlarms.Where(x => x.Code == 257));
            Assert.Equal(1, s.W.Tags.Get("Count_Long").I);
        }

        [Fact]
        public void TheClientShowsItsOwnValueOnlyUntilTheWriteComesBack()
        {
            var s = Make(pb =>
            {
                Write(pb, "High", "Tank1_Level", 150.0);
                Write(pb, "Fine", "Tank1_Level", 60.0);
                pb.Function("Read", "", Types.Real).Begin().Load("Tank1_Level").RetValue().End();
            });
            s.W.Tags.Set("Tank1_Level", 40.0);
            s.Call("High");
            Assert.Equal(150.0, s.Result("Read").D);
            s.W.Clock.Advance(1);
            Assert.Equal(40.0, s.Result("Read").D);
            s.Call("High");
            s.Call("Fine"); // a good write after it: its value stays
            Assert.Equal(60.0, s.Result("Read").D);
            s.W.Clock.Advance(1);
            Assert.Equal(60.0, s.Result("Read").D);
        }

        [Fact]
        public void ALocalVariableNeverShowsTheRefusedValue()
        {
            var s = Make(pb => Write(pb, "High", "LocUntyped", 50.0)); // 0..10
            var r = s.Call("High");
            Assert.Equal(0, r.Task.Result!.Value.I);
            Assert.Equal(0.0, Number(s.W.Tags.Get("LocStr")));
            Assert.Null(Alarm(s, 257));
            s.W.Clock.Advance(1);
            Assert.Equal("LocUntyped", Alarm(s, 257)!.ErrDesc);
        }

        [Fact]
        public void TagWriteFailsLateToo()
        {
            var s = Make(pb =>
            {
                Ret(pb, "late", "TagWrite", "Tank1_Level", "150", 0, 0, "");
                Ret(pb, "wait", "TagWrite", "Tank1_Level", "150", 0, 1, "");
                Ret(pb, "text", "TagWrite", "Tank1_Level", "abc", 0, 0, "");
                Ret(pb, "textWait", "TagWrite", "Tank1_Level", "abc", 0, 1, "");
                Ret(pb, "none", "TagWrite", "NoSuchTag", "1", 0, 0, "");
                Ret(pb, "noneWait", "TagWrite", "NoSuchTag", "1", 0, 1, "");
                foreach (string read in new[] { "late", "text" })
                    pb.Function(read + "Read", "", Types.Long)
                        .Begin()
                        .Load("Tank1_Level")
                        .Op("Pop")
                        .Call(read, 0)
                        .RetValue()
                        .End();
            });
            var r = s.Call("wait"); // waits: the write's own result, no error and no alarm
            Assert.Equal((257L, 0), (r.Task.Result!.Value.I, r.Task.Error));
            s.W.Clock.Advance(1);
            Assert.Null(Alarm(s, 257));
            // nothing reads the tag: the server checks the value, and only a call that waits learns of it
            foreach (string fn in new[] { "late", "text" })
            {
                r = s.Call(fn);
                Assert.Equal((0L, 0), (r.Task.Result!.Value.I, r.Task.Error));
            }
            s.W.Clock.Advance(1);
            Assert.Empty(s.W.Alarms.HardwareAlarms);
            r = s.Call("textWait");
            Assert.Equal((274L, 0), (r.Task.Result!.Value.I, r.Task.Error));
            // the task's code reads it: the refused value is a hardware alarm once the write comes back
            r = s.Call("lateRead");
            Assert.Equal((0L, 0), (r.Task.Result!.Value.I, r.Task.Error));
            Assert.Null(Alarm(s, 257));
            s.W.Clock.Advance(1);
            Assert.Equal("Tank1_Level", Alarm(s, 257)!.ErrDesc);
            // the client converts the value itself (WriteLocal): such a write is never sent, the
            // error is the statement's; the name is looked up after the call, so no error is raised
            r = s.Call("textRead");
            Assert.Equal((434L, 434), (r.Task.Result!.Value.I, r.Task.Error));
            r = s.Call("none");
            Assert.Equal((0L, 0), (r.Task.Result!.Value.I, r.Task.Error));
            r = s.Call("noneWait"); // only a call that waits learns of it
            Assert.Equal((424L, 0), (r.Task.Result!.Value.I, r.Task.Error));
        }

        [Fact]
        public void ARaisedErrorIsAHardwareAlarmUnlessSuppressedOrHandled()
        {
            // OnEvent type 2 runs first, with the raised code in IsError(); its 1 = handled
            var s = Make(pb =>
            {
                Handlers(pb);
                foreach (int answer in new[] { 0, 1 })
                {
                    pb.Function("OnError" + answer, "", Types.Long)
                        .Begin()
                        .Func("IsError", 0)
                        .Store("Motor_Speed")
                        .ConstInt(answer)
                        .RetValue()
                        .End();
                    Ret(pb, "OnE" + answer, "OnEvent", 2, "OnError" + answer);
                }
                Ret(pb, "cut", "StrMid", "abc", 10, 2); // 257, no halt
                pb.Function("quiet", "", Types.String)
                    .Begin()
                    .ConstInt(1)
                    .Func("ErrSet", 1)
                    .Op("Pop")
                    .ConstStr("abc")
                    .ConstInt(10)
                    .ConstInt(2)
                    .Func("StrMid", 3)
                    .RetValue()
                    .End();
            });
            s.Result("On");
            s.Call("quiet"); // ErrSet(1)
            Assert.Null(Alarm(s, 257));
            s.Result("OnE1");
            s.Call("cut");
            Assert.Equal(257.0, s.W.Tags.Get("Motor_Speed").D);
            Assert.Null(Alarm(s, 257)); // handled
            s.Result("OnE0");
            var r = s.Call("cut");
            Assert.Equal(257, r.Task.Error);
            var hw = Alarm(s, 257);
            Assert.NotNull(hw);
            Assert.Equal(("StrMid", "cut"), (hw!.Page, hw.ErrDesc));
            Assert.Equal(257, s.W.Tags.Get("LocInt").I); // IsError() in OnEvent type 23
        }
    }
}
