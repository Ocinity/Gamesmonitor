namespace Gamesmonitor;

/// <summary>
/// Entscheidet anhand der Bildhelligkeit, wann abgedunkelt und wann wieder freigegeben wird.
/// Reagiert auf bereits weiße Bilder und auf schnelle Aufhellungen, die in den nächsten Millisekunden weiß werden.
/// </summary>
internal sealed class WhiteDetector
{
    const int HistoryMs = 200, SlopeMs = 60, LookaheadMs = 70;

    readonly Queue<(long T, double Mean)> _history = new();
    long _darkSince, _releaseStart;

    public bool Dark { get; private set; }

    /// <summary>Verarbeitet ein Bild und liefert, ob jetzt abgedunkelt sein soll. Helligkeiten und Anteile von 0 bis 1.</summary>
    public bool Step(long now, double mean, double whiteFrac, double lowSatFrac, double threshold)
    {
        _history.Enqueue((now, mean));
        while (_history.Peek().T < now - HistoryMs) _history.Dequeue();
        double rise = mean - _history.Peek().Mean;

        if (!Dark)
        {
            bool white = whiteFrac >= 0.70 && mean >= threshold - 0.08;

            // Steigung der letzten Millisekunden fortschreiben: Ist das Bild gleich weiß?
            var from = _history.First(h => h.T >= now - SlopeMs);
            double slope = now > from.T ? (mean - from.Mean) / (now - from.T) : 0;
            bool soonWhite = lowSatFrac >= 0.80 && rise >= 0.15 && mean >= threshold - 0.35
                             && mean + slope * LookaheadMs >= threshold;
            bool rising = soonWhite || (lowSatFrac >= 0.85 && rise >= 0.20 && mean >= threshold - 0.15);

            if (white || rising)
            {
                Dark = true;
                _darkSince = now;
                _releaseStart = 0;
            }
        }
        else if (mean < threshold - 0.10 && whiteFrac < 0.5)
        {
            if (_releaseStart == 0) _releaseStart = now;
            if (now - _releaseStart >= 150 && now - _darkSince >= 300) Dark = false;
        }
        else _releaseStart = 0;
        return Dark;
    }
}
