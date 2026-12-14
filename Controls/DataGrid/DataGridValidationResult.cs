using System;
using System.Collections;
using System.Collections.Generic;
using Avalonia.Data;

namespace PatChes.Controls.DataGrid;

public enum DataGridValidationSeverity
{
    None = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
    InValid = 4
}

public sealed class DataGridValidationResult
{
    public DataGridValidationResult(string message, DataGridValidationSeverity severity = DataGridValidationSeverity.InValid)
    {
        Message = message;
        Severity = severity;
    }

    public string Message { get; }
    public DataGridValidationSeverity Severity { get; }
    public override string ToString() => Message;
}

internal readonly record struct ValidationSummary(
    DataGridValidationSeverity MaxSeverity,
    IReadOnlyList<DataGridValidationResult> Results)
{
    public static readonly ValidationSummary None = new(
        DataGridValidationSeverity.None,
        Array.Empty<DataGridValidationResult>());

    public bool HasIssues => MaxSeverity != DataGridValidationSeverity.None && Results.Count > 0;
    public bool HasErrors => MaxSeverity is DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid;
}

internal static class ValidationUtil
{
    public static ValidationSummary ExtractResults(IEnumerable? errors)
    {
        if (errors is null || errors is Array { Length: 0 } or ICollection { Count: 0 })
            return ValidationSummary.None;

        // Zero-allocation fast path for the common List<DataGridValidationResult> / DataGridValidationResult[] case.
        if (errors is IReadOnlyList<DataGridValidationResult> directList)
        {
            var maxSeverity = DataGridValidationSeverity.None;
            var allNonEmpty = true;
            for (var i = 0; i < directList.Count; i++)
            {
                var item = directList[i];
                if (item == null || string.IsNullOrEmpty(item.Message))
                {
                    allNonEmpty = false;
                    continue;
                }
                if (item.Severity > maxSeverity)
                    maxSeverity = item.Severity;
            }

            if (maxSeverity == DataGridValidationSeverity.None)
                return ValidationSummary.None;

            if (allNonEmpty)
                return new ValidationSummary(maxSeverity, directList);

            var filtered = new List<DataGridValidationResult>(directList.Count);
            for (var i = 0; i < directList.Count; i++)
            {
                var item = directList[i];
                if (item != null && !string.IsNullOrEmpty(item.Message))
                    filtered.Add(item);
            }
            return filtered.Count > 0
                ? new ValidationSummary(maxSeverity, filtered)
                : ValidationSummary.None;
        }

        List<DataGridValidationResult>? results = null;
        var highest = DataGridValidationSeverity.None;

        void Add(string? message, DataGridValidationSeverity severity)
        {
            if (string.IsNullOrEmpty(message))
                return;
            results ??= [];
            results.Add(new DataGridValidationResult(message, severity));
            if (severity > highest)
                highest = severity;
        }

        foreach (var entry in errors)
        {
            switch (entry)
            {
                case null:
                    continue;
                case DataGridValidationResult result:
                    if (!string.IsNullOrEmpty(result.Message))
                    {
                        results ??= [];
                        results.Add(result);
                        if (result.Severity > highest)
                            highest = result.Severity;
                    }
                    break;
                case DataValidationException dve:
                    AppendErrorData(dve.ErrorData, dve.Message, Add);
                    break;
                case Exception ex:
                    Add(ex.Message, DataGridValidationSeverity.InValid);
                    break;
                case string text:
                    Add(text, DataGridValidationSeverity.InValid);
                    break;
                default:
                    Add(entry.ToString(), DataGridValidationSeverity.InValid);
                    break;
            }
        }

        return results is { Count: > 0 } && highest != DataGridValidationSeverity.None
            ? new ValidationSummary(highest, results)
            : ValidationSummary.None;
    }

    public static bool HasErrorSeverity(IEnumerable? errors)
    {
        if (errors is null || errors is Array { Length: 0 } or ICollection { Count: 0 })
            return false;

        if (errors is IReadOnlyList<DataGridValidationResult> directList)
        {
            for (var i = 0; i < directList.Count; i++)
            {
                var item = directList[i];
                if (item != null && !string.IsNullOrEmpty(item.Message) &&
                    item.Severity is DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid)
                {
                    return true;
                }
            }
            return false;
        }

        foreach (var entry in errors)
        {
            if (entry == null)
                continue;
            var severity = entry switch
            {
                DataGridValidationResult r => r.Severity,
                Exception ex => GetValidationSeverity(ex),
                _ => DataGridValidationSeverity.InValid
            };
            if (severity is DataGridValidationSeverity.Error or DataGridValidationSeverity.InValid)
                return true;
        }

        return false;
    }

    private static void AppendErrorData(
        object? errorData,
        string fallbackMessage,
        Action<string?, DataGridValidationSeverity> add)
    {
        switch (errorData)
        {
            case null:
                add(fallbackMessage, DataGridValidationSeverity.InValid);
                break;
            case DataGridValidationResult result:
                add(result.Message, result.Severity);
                break;
            case string text:
                add(text, DataGridValidationSeverity.InValid);
                break;
            case IEnumerable enumerable:
                var addedAny = false;
                foreach (var item in enumerable)
                {
                    if (item is DataGridValidationResult r)
                    {
                        add(r.Message, r.Severity);
                        addedAny = true;
                    }
                    else if (item != null)
                    {
                        add(item.ToString(), DataGridValidationSeverity.InValid);
                        addedAny = true;
                    }
                }
                if (!addedAny)
                    add(fallbackMessage, DataGridValidationSeverity.InValid);
                break;
            default:
                add(errorData.ToString() ?? fallbackMessage, DataGridValidationSeverity.InValid);
                break;
        }
    }

    public static DataGridValidationSeverity GetValidationSeverity(IEnumerable<Exception> errors)
    {
        var severity = DataGridValidationSeverity.None;
        foreach (var error in errors)
        {
            var current = GetValidationSeverity(error);
            if (current > severity) severity = current;
        }
        return severity;
    }

    public static DataGridValidationSeverity GetValidationSeverity(Exception error)
    {
        if (error is DataValidationException dve && dve.ErrorData != null)
            return GetSeverityFromErrorData(dve.ErrorData);
        return DataGridValidationSeverity.InValid;
    }

    private static DataGridValidationSeverity GetSeverityFromErrorData(object errorData)
    {
        if (errorData is DataGridValidationResult result)
            return result.Severity;

        if (errorData is IEnumerable<DataGridValidationResult> results)
        {
            var severity = DataGridValidationSeverity.None;
            foreach (var item in results)
                if (item.Severity > severity) severity = item.Severity;
            return severity;
        }

        if (errorData is string)
            return DataGridValidationSeverity.InValid;

        if (errorData is IEnumerable enumerable)
        {
            var severity = DataGridValidationSeverity.None;
            foreach (var item in enumerable)
                if (item is DataGridValidationResult r && r.Severity > severity)
                    severity = r.Severity;
            return severity == DataGridValidationSeverity.None
                ? DataGridValidationSeverity.InValid
                : severity;
        }

        return DataGridValidationSeverity.InValid;
    }

    public static List<Exception> CreateValidationExceptions(IEnumerable errors)
    {
        var exceptions = new List<Exception>();
        foreach (var error in errors)
        {
            if (error == null) continue;
            if (error is Exception ex)
                exceptions.Add(ex);
            else
                exceptions.Add(new DataValidationException(error));
        }
        return exceptions;
    }
}
