using System.Windows;

namespace CYEKSoundFactory;

// One committed rack state: the frozen input plus every control that shapes it.
public sealed record RackSnapshot(Clip? Input, double[] Dials, Equalizer Eq, int OutputRate,
    bool Reverse, bool Normalize, bool Bypass, double A, double B);

public partial class MainWindow
{
    const int HistoryLimit = 32;
    readonly List<RackSnapshot> history = [];
    int historyAt = -1;
    bool restoring;

    RackSnapshot CaptureRack()
    {
        double a = 0, b = 1;
        if (input != null) { a = Output.A; b = Output.B; }
        return new(input, knobs.Select(k => k.Value).ToArray(), CurrentEq(), outputRate,
            Reverse.IsChecked == true, Norm.IsChecked == true, Bypass.IsChecked == true, a, b);
    }

    static bool SameRack(RackSnapshot x, RackSnapshot y) =>
        ReferenceEquals(x.Input, y.Input) && x.Dials.SequenceEqual(y.Dials) && x.Eq == y.Eq && x.OutputRate == y.OutputRate &&
        x.Reverse == y.Reverse && x.Normalize == y.Normalize && x.Bypass == y.Bypass && x.A == y.A && x.B == y.B;

    // Selecting a range is not an undo step. Before a destructive edit,
    // update its starting snapshot so Undo returns to that exact selection.
    void RememberRackRange()
    {
        if (!restoring && historyAt >= 0 && input != null && ReferenceEquals(history[historyAt].Input, input))
            history[historyAt] = history[historyAt] with { A = Output.A, B = Output.B };
    }

    // Called once per finished user action (drop, crop, toggle, drag end, wheel notch).
    void CommitRack()
    {
        if (restoring) return;
        var next = CaptureRack();
        if (historyAt >= 0 && SameRack(history[historyAt], next)) return;
        if (historyAt < history.Count - 1) history.RemoveRange(historyAt + 1, history.Count - historyAt - 1);
        history.Add(next);
        if (history.Count > HistoryLimit) history.RemoveAt(0);
        historyAt = history.Count - 1;
        UpdateHistoryButtons();
    }

    // Restored sessions start a fresh timeline so Undo never jumps back to an empty rack.
    void ResetHistory()
    {
        history.Clear();
        history.Add(CaptureRack());
        historyAt = 0;
        UpdateHistoryButtons();
    }

    void UpdateHistoryButtons()
    {
        RackUndo.IsEnabled = historyAt > 0;
        RackRedo.IsEnabled = historyAt >= 0 && historyAt < history.Count - 1;
    }

    void UndoClick(object sender, RoutedEventArgs e) => UndoRack();
    void RedoClick(object sender, RoutedEventArgs e) => RedoRack();

    void UndoRack()
    {
        if (historyAt <= 0) return;
        historyAt--;
        RestoreRack(history[historyAt]);
        UpdateHistoryButtons();
    }

    void RedoRack()
    {
        if (historyAt < 0 || historyAt >= history.Count - 1) return;
        historyAt++;
        RestoreRack(history[historyAt]);
        UpdateHistoryButtons();
    }

    void RestoreRack(RackSnapshot state)
    {
        restoring = true;
        try
        {
            if (state.Input == null)
            {
                ClearRackCore();
                return;
            }
            if (!ReferenceEquals(input, state.Input)) LoadRackCore(state.Input, false);
            else { dropId++; dropJob.Cancel(); }
            for (int i = 0; i < knobs.Count && i < state.Dials.Length; i++) knobs[i].SetValueDirect(state.Dials[i]);
            Reverse.IsChecked = state.Reverse; Norm.IsChecked = state.Normalize; Bypass.IsChecked = state.Bypass;
            RestoreBands(state.Eq);
            LowOn.IsChecked = state.Eq.Low.Enabled; HighOn.IsChecked = state.Eq.High.Enabled;
            LowHz.SetValueDirect(state.Eq.Low.Hz); HighHz.SetValueDirect(state.Eq.High.Hz);
            lowSlope = state.Eq.Low.Slope; highSlope = state.Eq.High.Slope;
            lowQ = state.Eq.Low.Q; highQ = state.Eq.High.Q;
            LowQ.SetValueDirect(lowQ); HighQ.SetValueDirect(highQ);
            outputRate = state.OutputRate;
            OutputHz.Content = outputRate == 0 ? "原采样率  ▾" : $"{outputRate / 1000d:0.##} kHz  ▾";
            if (state.A > 0 || state.B < 1) Output.SelectRegion(state.A, state.B); else Output.Reset();
            FxChange(this, null!);
        }
        finally { restoring = false; }
    }
}
