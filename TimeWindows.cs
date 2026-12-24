using System;
using System.Linq;
using System.Windows.Controls;

namespace FileExplorer;

// MONITOR-46: one list of time windows for every graph's range picker (Traffic Monitor, Control D and the
// Performance pages). A picker offers the windows its saved history can fill and opens on 3 hours.
internal static class TimeWindows
{
    internal static readonly (string Label,TimeSpan Span)[] All=
    [
        ("5 minutes",TimeSpan.FromMinutes(5)),("15 minutes",TimeSpan.FromMinutes(15)),("1 hour",TimeSpan.FromHours(1)),
        ("3 hours",TimeSpan.FromHours(3)),("8 hours",TimeSpan.FromHours(8)),("24 hours",TimeSpan.FromHours(24)),
        ("7 days",TimeSpan.FromDays(7)),("30 days",TimeSpan.FromDays(30)),("6 months",TimeSpan.FromDays(182)),("12 months",TimeSpan.FromDays(365)),
    ];
    internal static readonly TimeSpan Default=TimeSpan.FromHours(3);

    // The windows up to the longest the history keeps.
    internal static string[] UpTo(TimeSpan longest)=>All.Where(w=>w.Span<=longest).Select(w=>w.Label).ToArray();

    internal static TimeSpan Span(string label)=>All.FirstOrDefault(w=>w.Label==label).Span is {Ticks:>0} span?span:Default;
    internal static TimeSpan Span(ComboBox box)=>Span(box.SelectedItem as string);

    // Fills the picker with the windows up to the longest; the shown window stays while it is still offered,
    // else the picker opens on the default (or the longest offered, when that is shorter). True when it changed.
    internal static bool Fill(ComboBox box,TimeSpan longest)
    {
        var labels=UpTo(longest);
        if(box.ItemsSource is string[] shown&&shown.SequenceEqual(labels))return false;
        string keep=box.SelectedItem as string;
        box.ItemsSource=labels;
        int index=Array.IndexOf(labels,keep);
        if(index<0)index=Array.IndexOf(labels,All.First(w=>w.Span==Default).Label);
        box.SelectedIndex=index>=0?index:labels.Length-1;
        return true;
    }
    internal static void Select(ComboBox box,string label)=>box.SelectedIndex=Array.IndexOf((string[])box.ItemsSource,label);
}
