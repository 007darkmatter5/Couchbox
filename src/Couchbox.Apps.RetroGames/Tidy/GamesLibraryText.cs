namespace Couchbox.Launcher.Apps;

/// <summary>
/// The plain words of the Games library (tidy-up) screens. They live in Couchbox because the web settings page for the library
/// says the very same things; the Retro Games app uses them too (shared app API, compatibility 1).
/// </summary>
public static class GamesLibraryText
{
        public const string TidyText = "Tidy up my library";

        public const string LookingText = "Looking at your games…";

        public const string PleaseWaitText = "Please don't turn off the Couchbox.";

        public const string InterruptedText = "A tidy-up was interrupted.";

        public const string NothingToDoText = "Everything is already tidy.";

        public const string NothingNeedsText = "Nothing needs attention.";

        public const string NoMatchText = "No games match.";

        public const string NewerFirstText = GameTidyService.NewerFirstText;

        public static string StyleName(TidyStyle style) => style switch
        {
            TidyStyle.EsDe => "RetroArch / ES-DE style",
            TidyStyle.Plain => "Plain names",
            _ => "Couchbox style",
        };

        /// <summary>"remove the copier header from 1 SNES game" (the old-style extra 512 bytes some SNES files carry).</summary>
        public static string StripPlan(int n) => $"remove the copier header from {n} SNES {(n == 1 ? "game" : "games")}";

        public static string StripPreviewLine(int n) => $"{n} SNES {(n == 1 ? "game" : "games")} will have the copier header removed";

        public static string StrippedDone(int n) => $"the copier header was removed from {n} SNES {(n == 1 ? "game" : "games")}";

        public static string ConfirmSentence(TidyPreview p)
        {
            var parts = new List<string>();
            var n = p.Moved;
            if (p.Kind == TidyPreviewKind.Import)
            {
                n += p.Converted + p.Stripped;
                parts.Add($"file {n} new {(n == 1 ? "game" : "games")}");
            }
            else
            {
                if (p.Moved > 0)
                {
                    parts.Add($"move {p.Moved} {(p.Moved == 1 ? "game" : "games")}");
                }

                if (p.Stripped > 0)
                {
                    parts.Add(StripPlan(p.Stripped));
                }

                if (p.Converted > 0)
                {
                    parts.Add($"convert {p.Converted} .7z {(p.Converted == 1 ? "game" : "games")} to .zip");
                }
            }

            if (p.NeedsAttention > 0)
            {
                parts.Add($"put {p.NeedsAttention} {(p.NeedsAttention == 1 ? "file" : "files")} in Needs attention");
            }

            if (parts.Count == 0)
            {
                return "Go ahead?";
            }

            var sentence = parts.Count switch
            {
                1 => parts[0],
                2 => parts[0] + " and " + parts[1],
                _ => string.Join(", ", parts.Take(parts.Count - 1)) + ", and " + parts[^1],
            };
            return char.ToUpperInvariant(sentence[0]) + sentence[1..] + "?";
        }

        public static string UndoSentence(TidyRunSummary run) =>
            $"Put the files back the way they were before this? {run.Summary}";

        public static string ImportSentence(TidyResult r)
        {
            var filed = r.Moved + r.Converted + r.Stripped;
            var parts = new List<string> { $"{filed} new {(filed == 1 ? "game" : "games")} filed" };
            if (r.NeedsAttention > 0)
            {
                parts.Add($"{r.NeedsAttention} {(r.NeedsAttention == 1 ? "file" : "files")} in Needs attention");
            }

            return "Done. " + string.Join(", ", parts) + ".";
        }

        /// <summary>"Needs attention/x.zip -> SNES/Super Mario World (USA).zip": the service's From already starts with the Needs attention folder.</summary>
        public static string IdentifyLineText(AttentionPreview line) => $"{line.From} -> {line.To}";

    public const string NotSavedText = "Couldn't save that. Nothing changed.";
}
