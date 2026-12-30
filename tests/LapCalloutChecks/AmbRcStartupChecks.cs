using System.Text;
using IMRCRaceControl.Core;

static class AmbRcStartupChecks
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception(label); checks++; }
        var now = DateTimeOffset.UtcNow;

        // Published independent AMBrc identification reply from Flip Side Racing.
        var id = Convert.FromHexString("012409313534093709300931093109F8F90D0A");
        Check(AmbRcStartup.BaudRate == 9600 && AmbRcStartup.IsProfile("AMB / MyLaps RC2 (COM)"), "RC2 profile default");
        Check(!AmbRcStartup.IsProfile("USB / Serial (COM)") && !AmbRcStartup.IsProfile("Trackmate / USB Serial"), "Other profiles never opt in");
        Check(Convert.ToHexString(AmbRcStartup.IdentifyCommand) == "010D0A", "AMBrc identification probe");
        var startup = new AmbRcStartup();
        Check(startup.ModeCommand is null && startup.StartCommand is null, "Never start without decoder ID");
        startup.Observe(Encoding.ASCII.GetBytes("garbage 154\r\n"), now);
        Check(startup.DecoderId is null, "Do not infer ID from arbitrary digits");
        startup.Observe(Convert.FromHexString("01240931353409370D0A"), now);
        Check(startup.DecoderId is null, "Reject truncated ID");
        for (var i = 1; i < id.Length; i++)
        {
            var split = new AmbRcStartup();
            split.Observe(id.AsSpan(0, i), now);
            Check(split.DecoderId is null, "Partial identification is not a decoder ID");
            split.Observe(id.AsSpan(i), now);
            Check(split.DecoderId == "154" && !split.Active, "Fragmented identification is not active timing");
            Check(Convert.ToHexString(split.ModeCommand!) == "013F2C3135342C302C33372C302C0D0A", "Addressed mode command");
            Check(Convert.ToHexString(split.StartCommand!) == "013F2C3135342C302C31312C0D0A", "Addressed start command");
        }
        startup.Observe(id, now);
        Check(startup.DecoderId == "154" && !startup.Active, "Valid ID enables startup");
        var heartbeat = Convert.FromHexString("012309313030093130323809300978394239460D0A");
        for (var i = 1; i < heartbeat.Length; i++)
        {
            var observer = new AmbRcStartup();
            observer.Observe(heartbeat.AsSpan(0, i), now);
            Check(!observer.Active, "Partial heartbeat does not confirm timing");
            observer.Observe(heartbeat.AsSpan(i), now);
            Check(observer.Active && observer.ModeCommand is null && observer.StartCommand is null, "Active stream never receives startup");
        }
        startup.Observe(heartbeat, now);
        Check(startup.Active && startup.ModeCommand is null && startup.StartCommand is null, "Valid heartbeat after ID prevents reset");
        var bad = (byte[])heartbeat.Clone(); bad[^3] ^= 1;
        var malformed = new AmbRcStartup();
        malformed.Observe(bad, now);
        Check(!malformed.Active, "Bad heartbeat CRC is not confirmation");
        var passing = Encoding.ASCII.GetBytes("\u0001@\t100\t10\t1234567\t37.589\t130\t119\t2\txEB94\r\n");
        var running = new AmbRcStartup();
        running.Observe(passing, now);
        Check(running.Active, "Valid enhanced passing confirms active timing");
        var p3 = new AmbRcStartup();
        p3.Observe(Convert.FromHexString("8E021F00D6870000020001021A00070228000C01780601008104930F02008F"), now);
        Check(p3.Active && p3.StartCommand is null, "P3 timing already active; no legacy reset");
        var coalesced = new AmbRcStartup();
        coalesced.Observe(id.Concat(heartbeat).ToArray(), now);
        Check(coalesced.DecoderId == "154" && coalesced.Active && coalesced.StartCommand is null,
            "Coalesced ID and valid timing suppress startup");
        var legacy = Encoding.ASCII.GetBytes("@0102043820\r\n");
        Check(new AutomaticDecoder().Feed(legacy, now).Passings.Count == 1, "Generic USB still accepts AMB20");
        Check(new AutomaticDecoder(allowAmb20: false).Feed(legacy, now).Passings.Count == 0,
            "RC2 profile cannot score a truncated AMB20 transponder");
        Check(new AutomaticDecoder(allowAmb20: false).Feed(passing, now).Passings.Count == 1,
            "RC2 profile scores full enhanced IDs");
        return checks;
    }
}
