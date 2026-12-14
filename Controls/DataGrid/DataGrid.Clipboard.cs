using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;

namespace PatChes.Controls.DataGrid;

public partial class DataGrid
{
    private static readonly DataFormat<byte[]> HtmlClipboardFormat = DataFormat.CreateBytesPlatformFormat(
        OperatingSystem.IsWindows() ? "HTML Format" : OperatingSystem.IsMacOS() ? "public.html" : "text/html");

    private async Task CopySelectedCellsAsync()
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null || _selectedCells.Count == 0)
            return;

        var minRow = _selectedCells.Min(position => position.RowIndex);
        var maxRow = _selectedCells.Max(position => position.RowIndex);
        var minColumn = _selectedCells.Min(position => position.ColumnIndex);
        var maxColumn = _selectedCells.Max(position => position.ColumnIndex);
        var items = GetItemsList();
        var matrix = new List<IReadOnlyList<string>>(maxRow - minRow + 1);
        var copiedSelection = new HashSet<DataGridCellPosition>(_selectedCells);
        var source = ItemsSource;

        for (var rowIndex = minRow; rowIndex <= maxRow; rowIndex++)
        {
            var values = new List<string>(maxColumn - minColumn + 1);
            for (var columnIndex = minColumn; columnIndex <= maxColumn; columnIndex++)
            {
                var position = new DataGridCellPosition(rowIndex, columnIndex);
                if (!_selectedCells.Contains(position) || rowIndex < 0 || rowIndex >= items.Count ||
                    columnIndex < 0 || columnIndex >= Columns.Count)
                {
                    values.Add(string.Empty);
                    continue;
                }

                values.Add(GetCellClipboardText(items[rowIndex], Columns[columnIndex]));
            }
            matrix.Add(values);
        }

        var tsv = DataGridClipboardText.ToTsv(matrix);
        try
        {
            try
            {
                var item = new DataTransferItem();
                item.SetText(tsv);
                var html = DataGridClipboardText.ToHtml(matrix);
                item.Set(HtmlClipboardFormat, Encoding.UTF8.GetBytes(html));
                var transfer = new DataTransfer();
                transfer.Add(item);
                await clipboard.SetDataAsync(transfer);
            }
            catch (Exception)
            {
                await clipboard.SetTextAsync(tsv);
            }

            if (ReferenceEquals(source, ItemsSource))
                _viewport?.SelectionOverlay.Flash(copiedSelection);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DataGrid copy failed: {ex.Message}");
        }
    }

    private async Task PasteSelectedCellsAsync()
    {
        var topLevel = TopLevel.GetTopLevel(this);
        var clipboard = topLevel?.Clipboard;
        if (clipboard is null || IsReadOnly || _collectionRefreshQueued)
            return;

        var source = ItemsSource;
        var selection = new HashSet<DataGridCellPosition>(_selectedCells);
        var startBeforeRead = GetClipboardStartPosition();
        if (startBeforeRead is null)
            return;

        var items = GetItemsList();
        List<List<string>>? matrix = null;
        try
        {
            using var data = await clipboard.TryGetDataAsync();
            if (data is not null)
            {
                if (data.Contains(HtmlClipboardFormat) && await data.TryGetValueAsync(HtmlClipboardFormat) is { Length: > 0 } bytes)
                    matrix = DataGridClipboardText.ParseHtml(Encoding.UTF8.GetString(bytes));
                if (matrix is not null && !matrix.Any(row => row.Count > 0))
                    matrix = null;
                if (matrix is null && await data.TryGetTextAsync() is { Length: > 0 } text)
                    matrix = DataGridClipboardText.ParseTsv(text);
            }
            if (matrix is null && await clipboard.TryGetTextAsync() is { Length: > 0 } fallbackText)
                matrix = DataGridClipboardText.ParseTsv(fallbackText);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DataGrid paste failed: {ex.Message}");
            return;
        }

        if (matrix is not { Count: > 0 } || IsReadOnly || IsEditing || _collectionRefreshQueued ||
            !ReferenceEquals(topLevel, TopLevel.GetTopLevel(this)) || !ReferenceEquals(source, ItemsSource) ||
            !ReferenceEquals(items, GetItemsList()) || !selection.SetEquals(_selectedCells) ||
            startBeforeRead != GetClipboardStartPosition())
            return;

        var start = startBeforeRead.Value;
        var sourceRows = matrix.Select(row => row.ToArray()).ToArray();
        var sourceColumnCount = sourceRows.Max(row => row.Length);
        if (sourceColumnCount == 0)
            return;

        var selectionRows = selection.Count > 0 ? selection.Max(p => p.RowIndex) - start.RowIndex + 1 : 1;
        var selectionColumns = selection.Count > 0 ? selection.Max(p => p.ColumnIndex) - start.ColumnIndex + 1 : 1;
        var isRectangularSelection = selection.Count == (long)selectionRows * selectionColumns;
        var rowsFit = selectionRows % sourceRows.Length == 0;
        var columnsFit = selectionColumns % sourceColumnCount == 0;
        var targetRowCount = rowsFit && (isRectangularSelection || columnsFit) ? selectionRows : sourceRows.Length;
        var targetColumnCount = columnsFit && (isRectangularSelection || rowsFit) ? selectionColumns : sourceColumnCount;
        var fillSparseSelection = !isRectangularSelection &&
            (targetRowCount > sourceRows.Length || targetColumnCount > sourceColumnCount);

        using var history = BeginHistory();
        for (var rowOffset = 0; rowOffset < targetRowCount; rowOffset++)
        {
            var sourceValues = sourceRows[rowOffset % sourceRows.Length];
            for (var columnOffset = 0; columnOffset < targetColumnCount; columnOffset++)
            {
                var rowIndex = start.RowIndex + rowOffset;
                var columnIndex = start.ColumnIndex + columnOffset;
                var position = new DataGridCellPosition(rowIndex, columnIndex);
                if (fillSparseSelection && !selection.Contains(position))
                    continue;
                if (rowIndex < 0 || rowIndex >= items.Count || columnIndex < 0 || columnIndex >= Columns.Count)
                    continue;

                var item = items[rowIndex];
                var column = Columns[columnIndex];
                if (item is null ||
                    column is not DataGridBoundColumn boundColumn ||
                    string.IsNullOrWhiteSpace(boundColumn.BindingPath) ||
                    (column.IsReadOnly && column is not DataGridCheckBoxColumn) ||
                    (column is not DataGridCheckBoxColumn && !column.CanEditItem(item)))
                    continue;

                var property = DataGridBoundColumn.GetItemProperty(item, boundColumn.BindingPath);
                var sourceColumnIndex = columnOffset % sourceColumnCount;
                var clipboardValue = sourceColumnIndex < sourceValues.Length
                    ? sourceValues[sourceColumnIndex]
                    : string.Empty;
                if (property?.CanWrite != true ||
                    !TryConvertClipboardValue(clipboardValue, property.PropertyType, out var convertedValue))
                    continue;

                if (Equals(property.GetValue(item), convertedValue))
                    continue;

                WriteValue(item, property, convertedValue);
                _visibleRowTracker.BumpItemVersion(item);
            }
        }

        var target = new DataGridCellPosition(
            Math.Min(items.Count - 1, start.RowIndex + targetRowCount - 1),
            Math.Min(Columns.Count - 1, start.ColumnIndex + targetColumnCount - 1));

        var pastedRows = new List<object>();
        for (var row = start.RowIndex; row <= target.RowIndex; row++)
        {
            if (items[row] is { } item)
                pastedRows.Add(item);
        }

        RefreshSearchResults();
        UpdateReplaceStatus();
        _viewport?.TemplateLayer.RefreshItems();
        _viewport?.InvalidateBodyLayers();

        var refreshedItems = GetItemsList();
        var rowIndices = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        for (var row = 0; row < refreshedItems.Count; row++)
        {
            if (refreshedItems[row] is { } item)
                rowIndices.TryAdd(item, row);
        }

        var pastedSelection = new HashSet<DataGridCellPosition>();
        foreach (var item in pastedRows)
        {
            if (!rowIndices.TryGetValue(item, out var row))
                continue;
            for (var column = start.ColumnIndex; column <= target.ColumnIndex; column++)
                pastedSelection.Add(new DataGridCellPosition(row, column));
        }

        if (pastedSelection.Count > 0)
        {
            var anchor = pastedSelection.OrderBy(p => p.RowIndex).ThenBy(p => p.ColumnIndex).First();
            _cellSelectionAnchor = anchor;
            _currentPosition = anchor;
            ReplaceCellSelection(pastedSelection);
            _viewport?.SelectionOverlay.Flash(pastedSelection);
        }
    }

    private DataGridCellPosition? GetClipboardStartPosition()
    {
        if (_selectedCells.Count > 0)
        {
            return new DataGridCellPosition(
                _selectedCells.Min(position => position.RowIndex),
                _selectedCells.Min(position => position.ColumnIndex));
        }

        return _currentPosition;
    }

    private static string GetCellClipboardText(object? item, DataGridColumn column)
    {
        if (item is null)
            return string.Empty;

        if (column.ValueGetter is { } getter)
            return getter(item)?.ToString() ?? string.Empty;

        if (column is not DataGridBoundColumn boundColumn ||
            string.IsNullOrWhiteSpace(boundColumn.BindingPath))
            return string.Empty;

        if (DataGridBoundColumn.TryGetAnnotationValue(item, boundColumn.BindingPath, ignoreCase: false, out var val))
            return val?.ToString() ?? string.Empty;

        return DataGridBoundColumn.GetItemProperty(item, boundColumn.BindingPath)?.GetValue(item)?.ToString() ?? string.Empty;
    }

    private static bool TryConvertClipboardValue(string text, Type targetType, out object? convertedValue)
    {
        convertedValue = null;
        var valueType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (valueType == typeof(string))
        {
            convertedValue = text;
            return true;
        }

        if (string.IsNullOrWhiteSpace(text))
            return !targetType.IsValueType || Nullable.GetUnderlyingType(targetType) is not null;

        if (valueType == typeof(bool))
        {
            if (bool.TryParse(text, out var b))
            {
                convertedValue = b;
                return true;
            }
            return false;
        }

        if (valueType == typeof(int))
        {
            if (int.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out var i))
            {
                convertedValue = i;
                return true;
            }
            return false;
        }

        if (valueType == typeof(double))
        {
            if (double.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out var d))
            {
                convertedValue = d;
                return true;
            }
            return false;
        }

        if (valueType == typeof(decimal))
        {
            if (decimal.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out var m))
            {
                convertedValue = m;
                return true;
            }
            return false;
        }

        if (valueType == typeof(long))
        {
            if (long.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out var l))
            {
                convertedValue = l;
                return true;
            }
            return false;
        }

        try
        {
            convertedValue = Convert.ChangeType(text, valueType, CultureInfo.CurrentCulture);
            return convertedValue is not null;
        }
        catch (InvalidCastException)
        {
            return false;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }
}

// Spreadsheet clipboard codec: quoted TSV plus UTF-8 HTML/CF_HTML; no reflection or external parser.
internal static class DataGridClipboardText
{
    public static string ToTsv(IReadOnlyList<IReadOnlyList<string>> matrix) =>
        string.Join("\n", matrix.Select(row => string.Join("\t", row.Select(value =>
            value.IndexOfAny(['\t', '\r', '\n', '"']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value))));

    public static List<List<string>> ParseTsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else quoted = false;
                }
                else cell.Append(ch);
                continue;
            }
            if (ch == '"' && cell.Length == 0) quoted = true;
            else if (ch == '\t') { row.Add(cell.ToString()); cell.Clear(); }
            else if (ch is '\n' or '\r')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(cell.ToString()); cell.Clear(); rows.Add(row); row = new List<string>();
            }
            else cell.Append(ch);
        }
        if (row.Count > 0 || cell.Length > 0 || rows.Count == 0 || text.EndsWith('\t') || text.EndsWith('"'))
        { row.Add(cell.ToString()); rows.Add(row); }
        return rows;
    }

    public static string ToHtml(IReadOnlyList<IReadOnlyList<string>> matrix)
    {
        var fragment = "<meta charset=\"utf-8\"><table><tbody>" + string.Concat(matrix.Select(row =>
            "<tr>" + string.Concat(row.Select(cell => "<td style=\"white-space:pre-wrap\">" + WebUtility.HtmlEncode(cell)
                .Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "<br>") + "</td>")) + "</tr>")) + "</tbody></table>";
        if (!OperatingSystem.IsWindows()) return fragment;
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string prefix = "<html><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        var start = Encoding.UTF8.GetByteCount(string.Format(CultureInfo.InvariantCulture, header, 0, 0, 0, 0));
        var begin = start + Encoding.UTF8.GetByteCount(prefix);
        var end = begin + Encoding.UTF8.GetByteCount(fragment);
        return string.Format(CultureInfo.InvariantCulture, header, start, end + Encoding.UTF8.GetByteCount(suffix), begin, end) + prefix + fragment + suffix;
    }

    public static List<List<string>>? ParseHtml(string html)
    {
        var rows = new List<List<string>>();
        List<string>? row = null;
        StringBuilder? cell = null;
        var depth = 0;
        var span = 1;
        for (var i = html.IndexOf("<table", StringComparison.OrdinalIgnoreCase); i >= 0 && i < html.Length;)
        {
            if (html[i] != '<')
            {
                var end = html.IndexOf('<', i);
                if (end < 0) end = html.Length;
                cell?.Append(WebUtility.HtmlDecode(html[i..end]));
                i = end; continue;
            }
            if (html.AsSpan(i).StartsWith("<!--"))
            {
                var end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3; continue;
            }
            var close = html.IndexOf('>', i + 1);
            if (close < 0) break;
            var tag = html[(i + 1)..close].Trim();
            var closing = tag.StartsWith('/');
            var name = tag.TrimStart('/').Split([' ', '\t', '\r', '\n', '/'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToLowerInvariant();
            i = close + 1;
            if (name is "script" or "style" && !closing)
            {
                var end = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                i = end < 0 ? html.Length : end; continue;
            }
            if (name == "table")
            {
                depth += closing ? -1 : 1;
                if (depth == 0) break;
            }
            if (depth != 1) continue;
            if (name is "td" or "th" or "tr")
            {
                if (cell != null && row != null)
                {
                    row.Add(cell.ToString());
                    for (var c = 1; c < span; c++) row.Add(string.Empty);
                    cell = null;
                }
                if (name == "tr")
                {
                    if (row != null) rows.Add(row);
                    row = closing ? null : new List<string>();
                }
                else if (!closing)
                {
                    row ??= new List<string>(); cell = new StringBuilder(); span = 1;
                    var at = tag.IndexOf("colspan", StringComparison.OrdinalIgnoreCase);
                    if (at >= 0)
                    {
                        var value = tag[(at + 7)..].TrimStart(' ', '=', '\'', '"');
                        var digits = new string(value.TakeWhile(char.IsAsciiDigit).ToArray());
                        if (int.TryParse(digits, out var count)) span = Math.Clamp(count, 1, 1000);
                    }
                }
            }
            else if (name == "br") cell?.Append('\n');
        }
        if (cell != null && row != null) row.Add(cell.ToString());
        if (row != null) rows.Add(row);
        return rows.Count > 0 ? rows : null;
    }
}
