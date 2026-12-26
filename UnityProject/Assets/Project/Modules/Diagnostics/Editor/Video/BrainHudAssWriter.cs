using System;
using System.Globalization;
using System.Text;
using Project.TrafficAI.BrainAdapter;

namespace Project.Diagnostics.Editor
{
    internal static class BrainHudAssWriter
    {
        internal static void AppendAssHeader(StringBuilder sb, int width, int height)
        {
            sb.AppendLine("[Script Info]");
            sb.AppendLine("Title: Traffic Framework + BrainFramework Live Demo HUD");
            sb.AppendLine("ScriptType: v4.00+");
            sb.AppendLine($"PlayResX: {width}");
            sb.AppendLine($"PlayResY: {height}");
            sb.AppendLine("WrapStyle: 2");
            sb.AppendLine("ScaledBorderAndShadow: yes");
            sb.AppendLine();
            sb.AppendLine("[V4+ Styles]");
            sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
            sb.AppendLine("Style: HUD,Consolas,18,&H00F8FAFC,&H0000FFFF,&H4818100C,&H4818100C,0,0,0,0,100,100,0,0,3,8,0,7,18,18,14,1");
            sb.AppendLine();
            sb.AppendLine("[Events]");
            sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        }

        internal static void AppendAssHudDialogue(
            StringBuilder sb,
            double startSec,
            double endSec,
            int tick,
            int totalTicks,
            int activeVehicles,
            int targetVehicles,
            float meanSpeedKmh,
            BrainDecisionTelemetry telemetry,
            bool boulevardFocus,
            bool medianShot)
        {
            int shotLen = totalTicks / 3;
            string shotLabel;
            if (tick < shotLen)
            {
                shotLabel = boulevardFocus ? "Shot 1/3: Boulevard Overview" : "Shot 1/3: City Overview";
            }
            else if (tick < shotLen * 2)
            {
                shotLabel = medianShot ? "Shot 2/3: Boulevard Side View" :
                    boulevardFocus ? "Shot 2/3: Major Arterial Junction" : "Shot 2/3: Signaled Junction";
            }
            else
            {
                shotLabel = boulevardFocus ? "Shot 3/3: Rush Hour Multi-Lane" : "Shot 3/3: Multi-Lane Corridor";
            }

            long agg = telemetry.GetBrainSelectionCount(AggressiveCruiseBrain.DefaultBrainId);
            long norm = telemetry.GetBrainSelectionCount(NormalIdmBrain.DefaultBrainId);
            long caut = telemetry.GetBrainSelectionCount(CautiousCruiseBrain.DefaultBrainId);
            long keep = telemetry.GetBrainSelectionCount(KeepLaneBrain.DefaultBrainId);
            long ovt = telemetry.GetBrainSelectionCount(CongestionOvertakeBrain.DefaultBrainId);
            long flw = telemetry.GetBrainSelectionCount(FollowPlannedRouteBrain.DefaultBrainId);
            long lowC = telemetry.GetBrainSelectionCount(LeastCongestedTurnBrain.DefaultBrainId);

            string startStr = FormatAssTime(startSec);
            string endStr = FormatAssTime(endSec);

            string text = string.Format(
                CultureInfo.InvariantCulture,
                "{{\\an7}}{{\\b1\\c&H00F8BD38&}}TRAFFIC FRAMEWORK + BRAIN DEMO{{\\b0\\c&H00F8FAFC&}}  |  {0}  |  t={1:F1}s\\N" +
                "Active: {2}/{3}  |  Mean Speed: {4:F1} km/h  |  Brain Steps: {5}  |  Errors: {6}\\N" +
                "Long: Agg {7} / Norm {8} / Caut {9}  |  Lat: Keep {10} / Ovt {11}  |  Rte: Flw {12} / LowC {13}\\N" +
                "Legend: {{\\c&H00FFD11F&}}Cyan=Aggressive{{\\c&H00F8FAFC&}} | {{\\c&H005CE033&}}Green=Normal{{\\c&H00F8FAFC&}} | {{\\c&H001F5CFF&}}Orange=Cautious{{\\c&H00F8FAFC&}} | {{\\c&H0033E0FF&}}Gold=Overtake",
                shotLabel,
                startSec,
                activeVehicles,
                targetVehicles,
                meanSpeedKmh,
                telemetry.TotalSteps,
                telemetry.TotalErrors,
                agg,
                norm,
                caut,
                keep,
                ovt,
                flw,
                lowC);

            sb.Append("Dialogue: 0,")
              .Append(startStr)
              .Append(',')
              .Append(endStr)
              .Append(",HUD,,0,0,0,,")
              .AppendLine(text);
        }

        private static string FormatAssTime(double seconds)
        {
            if (seconds < 0.0) seconds = 0.0;
            int totalCs = (int)Math.Round(seconds * 100.0);
            int cs = totalCs % 100;
            int totalSec = totalCs / 100;
            int sec = totalSec % 60;
            int min = (totalSec / 60) % 60;
            int hr = totalSec / 3600;
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:D2}:{2:D2}.{3:D2}", hr, min, sec, cs);
        }
    }
}
