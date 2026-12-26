using System.Windows.Controls;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Lista zgłoszeń, w której można zaznaczyć wiele wierszy naraz jednym poleceniem.</summary>
public sealed class IssueListView : ListView
{
    /// <summary>Dodawanie po jednym trwałoby przy tysiącach wierszy kilka sekund.</summary>
    public void SelectRows(IReadOnlyList<IssueRow> rows) => SetSelectedItems(rows);
}
