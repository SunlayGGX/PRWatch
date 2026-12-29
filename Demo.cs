// The pull request the PR viewer's demo shows, on a site that is only in memory (see Demo in Ui.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

class DemoRepo : Repo
{
    const string Decoder = "src/decoder/StreamDecoder.cs", Late = "src/decoder/LateFrames.cs", Queue = "src/decoder/FrameQueue.cs", Docs = "docs/decoder.md",
        Tests = "tests/decoder/LateFramesTests.cs", OldOverlay = "src/ui/DebugOverlay.cs", Overlay = "src/ui/StatsOverlay.cs", Timer = "src/decoder/LegacyTimer.cs", Formats = "tests/data/formats.json";
    // Its commits, oldest first: where it left its target, its first push, the second, and the one that comes in while it is open.
    const string Base = "b0b0b0b0b0b0", First = "1a2b3c4d5e6f", Second = "2f4e6ef8a0c1", Third = "3d5c7b9a1e2f";

    static readonly Dictionary<string, Dictionary<string, string>> versions = new Dictionary<string, Dictionary<string, string>>(); // per commit, per path

    readonly List<Discussion> discussions = new List<Discussion>();
    readonly object gate = new object();
    DateTime opened;
    bool draft;
    int last;

    static DemoRepo()
    {
        var v = versions[Base] = new Dictionary<string, string>();
        v[Decoder] = @"using System;
using System.Collections.Generic;

namespace Acme.Engine.Decoding
{
    // Decodes a stream's packets, one frame at a time.
    public sealed class StreamDecoder : IDisposable
    {
        readonly IPacketSource source;
        readonly FrameQueue queue;
        readonly Clock clock;
        bool disposed;

        public StreamDecoder(IPacketSource source, FrameQueue queue, Clock clock)
        {
            this.source = source;
            this.queue = queue;
            this.clock = clock;
        }

        public int Decoded { get; private set; }

        // False: the stream is over.
        public bool Step()
        {
            Packet packet = source.Next();
            if (packet == null) return false;
            Frame frame = Decode(packet);
            queue.Push(frame);
            Decoded++;
            return true;
        }

        Frame Decode(Packet packet)
        {
            var frame = new Frame(packet.Time, packet.Width, packet.Height);
            for (int plane = 0; plane < packet.Planes; plane++)
            {
                byte[] data = packet.Read(plane);
                frame.Write(plane, data);
            }
            return frame;
        }

        // The longest a packet may take before the stream is declared stuck.
        public TimeSpan Timeout { get { return TimeSpan.FromSeconds(5); } }

        public void Flush()
        {
            source.Reset();
            queue.Clear();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            source.Dispose();
        }
    }
}
";
        v[Queue] = @"using System.Collections.Generic;

namespace Acme.Engine.Decoding
{
    public sealed class FrameQueue
    {
        readonly Queue<Frame> frames = new Queue<Frame>();
        readonly int capacity;

        public FrameQueue(int capacity) { this.capacity = capacity; }

        public void Push(Frame frame)
        {
            lock (frames)
            {
                if (frames.Count == capacity) frames.Dequeue();
                frames.Enqueue(frame);
            }
        }

        public void Clear() { frames.Clear(); }
    }
}
";
        v[Docs] = "# Decoder\n\nReads packets, decodes them and queues the frames.\n\n## Threads\n\n`Step` runs on the decoder's own thread.\n\n## Limits\n\n- One stream per decoder\n- 8-bit formats only\n";
        v[OldOverlay] = "namespace Acme.Engine.Ui\n{\n    // What the engine is doing, over the picture.\n    public sealed class DebugOverlay\n    {\n        public string Text(StreamDecoder decoder)\n        {\n            return \"decoded \" + decoder.Decoded;\n        }\n    }\n}\n";
        v[Timer] = "namespace Acme.Engine.Decoding\n{\n    // Kept for the old player.\n    static class LegacyTimer\n    {\n        public static long Ticks { get { return System.Environment.TickCount; } }\n    }\n}\n";
        v[Formats] = "{\n" + string.Join(",\n", Enumerable.Range(1, 60).Select(i => "  \"format" + i + "\": { \"planes\": " + (i % 3 + 1) + " }")) + "\n}\n";

        v = versions[First] = new Dictionary<string, string>(v);
        v.Remove(OldOverlay);
        v.Remove(Timer);
        v[Decoder] = v[Decoder].Replace("        public int Decoded { get; private set; }\n", "        public int Decoded { get; private set; }\n        public int Dropped { get; private set; }\n")
            .Replace("            queue.Push(frame);\n", "            if (frame.Time < clock.Now)\n            {\n                Dropped++; // too late to be shown\n                return true;\n            }\n            queue.Push(frame);\n")
            .Replace("TimeSpan.FromSeconds(5)", "TimeSpan.FromSeconds(2)");
        v[Queue] = v[Queue].Replace("{ frames.Clear(); }", "{ lock (frames) frames.Clear(); }");
        v[Docs] = v[Docs].Replace("## Limits", "## Late frames\n\nA frame whose time has passed is dropped: it's decoder counts them in `Dropped`.\n\n## Limits");
        v[Overlay] = versions[Base][OldOverlay].Replace("DebugOverlay", "StatsOverlay").Replace("\"decoded \" + decoder.Decoded;", "\"decoded \" + decoder.Decoded + \", dropped \" + decoder.Dropped;");
        v[Formats] = v[Formats].Replace("\"format31\": { \"planes\": 2 }", "\"format31\": { \"planes\": 3 }");

        v = versions[Second] = new Dictionary<string, string>(v);
        v[Decoder] = v[Decoder].Replace("        readonly Clock clock;\n", "        readonly Clock clock;\n        readonly LateFrames late;\n")
            .Replace("FrameQueue queue, Clock clock)", "FrameQueue queue, Clock clock, LateFrames late)").Replace("            this.clock = clock;\n", "            this.clock = clock;\n            this.late = late;\n")
            .Replace("if (frame.Time < clock.Now)", "if (late.IsLate(frame.Time, clock.Now))");
        v[Late] = @"using System;

namespace Acme.Engine.Decoding
{
    // Tells which frames are too late to be worth showing.
    public sealed class LateFrames
    {
        readonly TimeSpan tolerance;

        // tolerance: how late a frame may be; one refresh of the screen is a good start.
        public LateFrames(TimeSpan tolerance) { this.tolerance = tolerance; }

        public bool IsLate(TimeSpan frame, TimeSpan now)
        {
            return now - frame > tolerance;
        }
    }
}
";
        v[Tests] = @"using System;
using Xunit;

namespace Acme.Engine.Decoding.Tests
{
    public class LateFramesTests
    {
        static readonly TimeSpan refresh = TimeSpan.FromMilliseconds(16);

        [Fact]
        public void A_frame_on_time_is_kept() { Assert.False(new LateFrames(refresh).IsLate(refresh, refresh)); }

        [Fact]
        public void A_frame_two_refreshes_late_is_dropped() { Assert.True(new LateFrames(refresh).IsLate(TimeSpan.Zero, refresh + refresh)); }
    }
}
";

        v = versions[Third] = new Dictionary<string, string>(v);
        v[Decoder] = v[Decoder].Replace("            queue.Clear();\n", "            queue.Clear();\n            Dropped = 0;\n");
        v[Docs] = v[Docs].Replace("it's decoder", "the decoder");
    }

    static int LineOf(string commit, string path, string text) { return Diff.Lines(versions[commit][path]).FindIndex(l => l.Contains(text)) + 1; }

    public DemoRepo()
    {
        Func<string, string, string, string, double, Discussion> say = (who, path, text, line, hours) =>
        {
            var d = new Discussion { Id = "d" + ++last, Url = "https://example.com/acme/engine/pull/1198#" + last, Path = path, CanReply = true, CanResolve = path != null, Sha = path == null ? null : First };
            d.Notes.Add(new Note { Id = "n" + last, Who = who, Text = text, At = DateTime.UtcNow.AddHours(-hours), Edit = who == "Me" ? "n" + last : null });
            if (path != null) d.Line = d.Start = LineOf(First, path, line);
            discussions.Add(d);
            return d;
        };
        say("Sam", null, "Nice, the player stutters much less with this. Can we have it in the next release?", null, 26);
        Discussion tolerance = say("Sam", Decoder, "A frame late by *less than one refresh* is still worth showing. Allow some tolerance?\n\n```suggestion\n            if (clock.Now - frame.Time > tolerance)\n```", "if (frame.Time < clock.Now)", 25);
        tolerance.Start = tolerance.Line - 1;
        tolerance.Notes.Add(new Note { Id = "n" + ++last, Who = "Dana", Text = "Good point: `LateFrames` decides now, with a tolerance.", At = DateTime.UtcNow.AddHours(-3) });
        say("Me", Decoder, "Shouldn't a flush reset `Dropped` too?", "queue.Clear();", 24);
        Discussion done = say("Me", Queue, "This ran without the lock before: was it a bug?", "lock (frames) frames.Clear()", 24);
        done.Notes.Add(new Note { Id = "n" + ++last, Who = "Dana", Text = "Yes, it crashed about once a week.", At = DateTime.UtcNow.AddHours(-23) });
        done.Resolved = true;
    }

    public override PrDetails Detail(Pr p, PrDetails before)
    {
        Thread.Sleep(500);
        lock (gate)
        {
            if (opened == DateTime.MinValue) opened = DateTime.UtcNow;
            string head = DateTime.UtcNow - opened > TimeSpan.FromSeconds(50) ? Third : before == null ? Second : before.Head; // a new commit comes in
            var d = new PrDetails { Head = head, Tip = Base, Base = Base, Behind = 4, Draft = draft, Discussions = J.Parse<List<Discussion>>(J.Write(discussions)),
                Description = "Frames that come too late are decoded, queued, then thrown away by the display: a slow network makes the player **stutter**.\n\nThey are now dropped as soon as they are decoded.\n\n"
                    + "- [x] `LateFrames` decides, with a tolerance\n- [x] The overlay shows how many were dropped\n- [ ] Measure it on the wall\n" };
            foreach (Discussion x in d.Discussions.Where(x => x.Path != null))
            {
                x.Now = Diff.Map(Diff.Common(Diff.Lines(versions[x.Sha][x.Path]), Diff.Lines(versions[head][x.Path])), x.Line);
                foreach (Note n in x.Notes) n.At = n.At.ToUniversalTime();
            }
            Dictionary<string, string> a = versions[Base], b = versions[head];
            foreach (string path in b.Keys)
            {
                string old = path == Overlay ? OldOverlay : path, was, now = b[path];
                bool there = a.TryGetValue(old, out was);
                if (there && was == now) continue;
                d.Files.Add(new FileDiff { Path = path, OldPath = old, Blob = Diff.Hash(now), Status = !there ? "added" : old != path ? "renamed" : "modified", Missing = path == Formats,
                    Hunks = path == Formats ? new List<Hunk>() : Diff.Between(was, now) }.Seal(head));
            }
            d.Files.Add(new FileDiff { Path = Timer, OldPath = Timer, Status = "deleted", Hunks = Diff.Between(a[Timer], "") }.Seal(head));
            d.Files.Add(new FileDiff { Path = "tests/data/pattern.png", OldPath = "tests/data/pattern.png", Status = "added", Blob = "png", Binary = true }.Seal(head));
            return d;
        }
    }

    protected override List<CiStep> Steps(Pr p, PrDetails d)
    {
        bool passed = d.Head == Third;
        Func<string, string, string, int, string, CiStep> step = (group, name, state, seconds, note) => new CiStep { Id = d.Head + "/" + name, Group = group, Name = name, State = state, Seconds = seconds, Note = note, Url = p.Url };
        return new List<CiStep> { step("Build", "windows-x64", "success", 412, null), step("Build", "linux-x64", "success", 287, null), step("Tests", "unit-tests", passed ? "success" : "failed", 94, passed ? null : "script failure"),
            step("Tests", "lint", "warning", 12, "script failure"), step("Tests", "gpu-tests", "running", -1, null), step("Package", "installer", passed ? "waiting" : "skipped", -1, null) };
    }

    protected override string Log(string id)
    {
        Thread.Sleep(500);
        if (id.EndsWith("installer")) return "";
        var log = new System.Text.StringBuilder("\x1B[32mRunning on runner-7\x1B[0m\n");
        for (int i = 1; i <= 3400; i++) log.Append("  Passed Acme.Tests.Case").Append(i).Append(" [2 ms]\n");
        if (id.EndsWith("unit-tests") && !id.StartsWith(Third)) log.Append("  Failed LateFramesTests.A_frame_on_time_is_kept [14 ms]\n  Error Message:\n   Assert.False() Failure\n   Expected: False\n   Actual:   True\n  Stack Trace:\n     at LateFramesTests.A_frame_on_time_is_kept() in tests/decoder/LateFramesTests.cs:line 9\n\nFailed!  - Failed: 1, Passed: 3400, Skipped: 0, Total: 3401\nERROR: Job failed: exit code 1\n");
        return log.ToString();
    }

    public override string File(PrDetails d, string path, string commit)
    {
        Thread.Sleep(200);
        string text;
        return versions[commit].TryGetValue(path, out text) ? text : null;
    }

    // Takes everything but a comment that says "refuse me", to see what a refusal looks like.
    public override void Post(Pr p, Draft d)
    {
        Thread.Sleep(700);
        if ((d.Text ?? "").Contains("refuse me")) throw new ApiException(422, "the site says no, as you asked.");
        if ((d.Text ?? "").Contains("time out")) throw new ApiException(0, "The operation has timed out.");
        lock (gate)
        {
            Discussion on = discussions.FirstOrDefault(x => x.Id == d.On);
            var note = new Note { Id = "n" + ++last, Who = "Me", Text = d.Text, At = DateTime.UtcNow, Edit = "n" + last };
            if (d.Kind == "resolve" || d.Kind == "reopen") on.Resolved = d.Kind == "resolve";
            else if (d.Kind == "reply") on.Notes.Add(note);
            else if (d.Kind == "edit") on.Notes.First(n => n.Id == d.Note).Text = d.Text;
            else discussions.Add(new Discussion { Id = "d" + last, Url = p.Url, Path = d.Path, Sha = d.Path == null ? null : d.Sha, CanReply = true, CanResolve = d.Path != null, Old = d.OldSide,
                Line = d.To == null ? 0 : d.OldSide ? d.To.Old : d.To.New, Start = d.From == null ? 0 : d.OldSide ? d.From.Old : d.From.New, Notes = new List<Note> { note } });
        }
    }

    public override bool SetDraft(Pr p, bool on)
    {
        Thread.Sleep(700);
        lock (gate) draft = on;
        return true;
    }

    // As Claude writes one, about the second push.
    public static string Report
    {
        get
        {
            return "# Review: drop late frames\n\nThe idea is right, and the policy is easy to test on its own. Two things to look at before it goes in.\n\n## Must fix\n\n"
                + "**1. Every frame is dropped after a pause** (`" + Late + ":" + LineOf(Second, Late, "return now - frame") + "`)\n\n`Clock.Now` keeps running while the player is paused, so on resume *every* queued packet is late "
                + "and the picture freezes until the stream catches up:\n\n```csharp\nplayer.Pause();   // 10 s\nplayer.Resume();  // 600 frames late, all dropped\n```\n\nKeep at least one frame out of N, or resync the clock on resume.\n\n"
                + "**Suggested comment:**\n> After a pause every frame is late, so they are all dropped until the stream catches up. Could we resync the clock on resume, or keep one frame out of N?\n\n## Should fix\n\n"
                + "**2. The timeout went from 5 s to 2 s** (`" + Decoder + ":" + LineOf(Second, Decoder, "TimeSpan Timeout") + "`)\n\nNot in the description, and slow storage does take 3 s to wake up. On purpose?\n\n## Nits\n\n"
                + "- **`" + Docs + ":" + LineOf(Second, Docs, "it's decoder") + "`:** \"it's decoder\" should be \"the decoder\".\n- The description does not say that late frames are now counted.\n\n## Nice to have\n\n- **3.** A `Dropped` rate per second would read better in the overlay than a total.\n\n## Done well\n\nThe tolerance is a constructor argument, so tests need no clock. `FrameQueue.Clear` now takes the lock.\n\n"
                + "| Checked | Result |\n|---|---|\n| Build | passes |\n| Tests | 212 pass, 2 new |\n| Old callers of `StreamDecoder` | both updated |\n\nVerdict: changes requested\n";
        }
    }

    // Not used in the demo.
    public override string Me() { throw new NotSupportedException(); }
    public override List<Pr> Open(string me) { throw new NotSupportedException(); }
    public override string StateOf(int number) { throw new NotSupportedException(); }
    public override string Merge(Pr p, List<Pr> dependents) { throw new NotSupportedException(); }
    public override void AddReviewer(Pr p) { throw new NotSupportedException(); }
    public override void Approve(Pr p) { throw new NotSupportedException(); }
}

// Stands for Claude Code in the demo's chats: takes and gives the same lines of JSON.
class DemoClaude
{
    readonly Chat chat;

    public DemoClaude(Chat chat) { this.chat = chat; }

    void Write(string type, params object[] rest) { chat.Feed(J.Write(J.O(new object[] { "type", type }.Concat(rest).ToArray()))); }
    void Block(params object[] block) { Write("assistant", "message", J.O("content", new object[] { J.O(block) })); }
    void Act(string tool, string what) { Block("type", "tool_use", "name", tool, "input", J.O("description", what)); Thread.Sleep(1200); }
    void Say(string text) { Block("type", "text", "text", text); Write("result", "subtype", "success", "is_error", false); }

    public void Take(string line)
    {
        object o = J.Parse(line);
        string said = J.S(o, "message.content") ?? "", verdict = J.S(o, "response.response.behavior");
        Thread.Sleep(600);
        if (verdict == "allow") Say("Pushed as `3d5c7b9`.\n\n<answer>Yes, it should: `Flush` resets it now.</answer>");
        else if (verdict != null) Say("Not pushed, then. What should I change first?");
        else if (said.StartsWith("Go ahead"))
        {
            Act("Edit", "src/decoder/StreamDecoder.cs");
            Act("Bash", "Run the decoder's tests");
            Write("control_request", "request_id", "ask1", "request", J.O("subtype", "can_use_tool", "tool_name", "Bash", "input", J.O("command", "git push origin HEAD:fix/late-frames")));
        }
        else if (said.StartsWith("Deal with one"))
        {
            Act("Bash", "Read the pull request's changes");
            Act("Grep", "Dropped");
            Say(said.Remove(said.IndexOf("</comment>")).Contains("Shouldn't a flush") ? "The comment is right. `Flush` empties the queue, but `Dropped` keeps counting from the stream before: the overlay (`src/ui/StatsOverlay.cs:8`) then shows frames nobody waited for.\n\n"
                + (chat.Tree == null ? "<answer>Right: `Flush` should set `Dropped` back to 0, the overlay counts the stream before otherwise.</answer>"
                : "I would set `Dropped` back to 0 in `Flush`, and add a test. `Decoded` has the same problem, but it was so before this pull request: I would leave it.\n\nShall I?")
                : "No code to change: the last commit already does what it asks for.\n\n<answer>Done in the last push, `LateFrames` decides with a tolerance.</answer>");
        }
        else if (said.StartsWith("You are a copy"))
        {
            Act("Bash", "Fetch the pull request's last commit");
            Say("Fair point, but `tests/decoder/LateFramesTests.cs:9` expects otherwise. I keep the finding, as a question to the author.");
        }
        else if (said.StartsWith("I am reading"))
        {
            Act("Grep", "IsLate");
            Say("It drops a frame that is **too late to be shown** before it gets in the queue, and counts it.\n\n- `LateFrames` says what too late is: `src/decoder/LateFrames.cs:15`\n- The count shows in the overlay: `src/ui/StatsOverlay.cs:8`\n\nBefore, "
                + "such a frame was decoded, queued, then thrown away by the display.");
        }
        else Say("This is sample data: the real Claude would answer that.");
    }
}
