namespace PcMieru.Gui;

internal static partial class SmokeRun
{
    private sealed partial class Runner
    {
        /// <summary>
        /// The status bar after the interval box was taken out of it: no part of the window but the settings page's box sets the interval, and none of the status bar's own texts says "update" or "refresh"
        /// (in either language, running and paused), so that word stays with updating the app. The pause is switched on and off through the context, as the button does, and left as it was.
        /// </summary>
        private void FooterChecks()
        {
            var outside = FooterRules.IntervalControlsOutsideSettings(form);
            Check("footer: nothing but the settings page can set the interval", outside.Count == 0, string.Join(", ", outside));
            var wasPaused = context.Pump.Paused;
            var language = Strings.Current;
            try
            {
                foreach (var shown in new[] { Language.Ja, Language.En })
                {
                    context.SetLanguage(shown);
                    foreach (var paused in new[] { false, true })
                    {
                        context.SetPaused(paused);
                        var words = FooterRules.UpdateWordsInFooter(form);
                        Check($"footer: no bare update/refresh word in the status bar ({shown}, {(paused ? "paused" : "running")})", words.Count == 0, string.Join(" | ", words));
                    }
                }
            }
            finally
            {
                context.SetLanguage(language);
                context.SetPaused(wasPaused);
            }
        }
    }
}
