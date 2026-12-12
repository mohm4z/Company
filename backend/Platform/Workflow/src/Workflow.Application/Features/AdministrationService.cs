using System.Text.Json;
using BB.Domain;
using BB.Application.Paging;
using Workflow.Application.Models;
using Workflow.Application.Administration;
using Workflow.Application.Cases;
using Workflow.Application.Ports;
using Workflow.Domain;
using Workflow.Domain.Administration;
using Workflow.Domain.Data;
using Workflow.Domain.Definitions;

namespace Workflow.Application.Features;

public sealed record SettingDto(string Owner, string Key, string Scope, JsonElement Value, DateTime UpdatedAt, Guid? UpdatedBy);

public sealed record CalendarDto(
    string Owner,
    string Code,
    string TimeZone,
    IReadOnlyDictionary<string, string[]> Week,
    IReadOnlyDictionary<string, string[]> Days,
    DateTime UpdatedAt,
    Guid? UpdatedBy);

public sealed record CalendarInput(string? TimeZone, IReadOnlyDictionary<string, string[]>? Week, IReadOnlyDictionary<string, string[]>? Days);

/// <summary>
/// What an administrator keeps for the definitions to read: settings by key, and the calendars deadlines in
/// business time are counted on. A change is used by the next command of a case; no case is touched by it.
/// </summary>
public sealed class AdministrationService(IWorkflowStore store, CaseRunner runner)
{
    private const int MaxValueLength = 2000;

    public async Task<IReadOnlyList<SettingDto>> SettingsAsync(string? owner, CancellationToken cancellationToken) =>
        [.. (await store.ListSettingsAsync(cancellationToken, owner)).Select(Of)];

    /// <summary>Writes the value of a setting for an owner (or <c>*</c>) at a scope (or <c>*</c>).</summary>
    public async Task<Result<CursorPage<SettingDto>>> SettingsPageAsync(string? owner, string? cursor, int size, CancellationToken cancellationToken)
    {
        const string view = "settings";
        if (!CatalogCursor.TryRead(cursor, view, size, out var after)) return WorkCursor.Invalid;
        var rows = await store.ListSettingsAsync(cancellationToken, owner, after, size + 1);
        return CatalogCursor.Page(rows.Select(Of).ToList(), size, s => new(view, s.Owner, s.Key, s.Scope));
    }

    public async Task<Result<CursorPage<CalendarDto>>> CalendarsPageAsync(string? cursor, int size, CancellationToken cancellationToken)
    {
        const string view = "calendars";
        if (!CatalogCursor.TryRead(cursor, view, size, out var after)) return WorkCursor.Invalid;
        var rows = await store.ListCalendarsAsync(cancellationToken, after, size + 1);
        return CatalogCursor.Page(rows.Select(Of).ToList(), size, c => new(view, c.Owner, c.Code));
    }

    public async Task<Result<SettingDto>> PutSettingAsync(string owner, string key, string? scope, string? valueJson, Guid? by, CancellationToken cancellationToken)
    {
        scope ??= Setting.Any;
        if (Refuse(owner, scope, WorkflowErrors.Setting.Invalid) is { } refusal)
        {
            return refusal;
        }

        if (!DefinitionFormats.IsSettingKey(key))
        {
            return WorkflowErrors.Setting.Invalid with { Field = "key", Message = "The key of the setting is not valid." };
        }

        if (string.IsNullOrWhiteSpace(valueJson) || !DataValue.TryParse(valueJson, out var value) || value is DataNull)
        {
            return WorkflowErrors.Setting.Invalid with { Field = "value", Message = "The setting needs a value: a text, a number, true or false, a list or an object." };
        }

        var text = value.ToJson(sortKeys: true);
        if (text.Length > MaxValueLength)
        {
            return WorkflowErrors.Setting.Invalid with { Field = "value", Message = $"The value of a setting is at most {MaxValueLength} characters of JSON." };
        }

        var now = runner.Now;
        var setting = await store.FindSettingAsync(owner, key, scope, cancellationToken);
        if (setting is null)
        {
            setting = new Setting(owner, key, scope, text, now) { UpdatedBy = by };
            store.Add(setting);
        }
        else
        {
            setting.Value = text;
            setting.UpdatedAt = now;
            setting.UpdatedBy = by;
            setting.RowVersion++;
        }

        await runner.SaveAsync(cancellationToken);
        return Of(setting);
    }

    public async Task<Result> DeleteSettingAsync(string owner, string key, string? scope, CancellationToken cancellationToken)
    {
        var setting = await store.FindSettingAsync(owner, key, scope ?? Setting.Any, cancellationToken);
        if (setting is null)
        {
            return Result.Failure(WorkflowErrors.Setting.NotFound);
        }

        store.Remove(setting);
        await runner.SaveAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<IReadOnlyList<CalendarDto>> CalendarsAsync(CancellationToken cancellationToken) =>
        [.. (await store.ListCalendarsAsync(cancellationToken)).Select(Of)];

    public async Task<Result<CalendarDto>> GetCalendarAsync(string owner, string code, CancellationToken cancellationToken) =>
        await store.FindCalendarAsync(owner, code, cancellationToken) is { } calendar ? Of(calendar) : WorkflowErrors.Calendar.NotFound;

    /// <summary>Writes a calendar whole: its time zone, its week and the days that differ from the week.</summary>
    public async Task<Result<CalendarDto>> PutCalendarAsync(string owner, string code, CalendarInput? input, Guid? by, CancellationToken cancellationToken)
    {
        if (Refuse(owner, Setting.Any, WorkflowErrors.Calendar.Invalid) is { } refusal)
        {
            return refusal;
        }

        // A definition names its calendar with a word of its owner's vocabulary; the column holds a hundred characters.
        if (!DefinitionFormats.IsWord(code) || code.Length > 100)
        {
            return WorkflowErrors.Calendar.Invalid with { Field = "code", Message = "The code of the calendar is not valid." };
        }

        var problems = new List<string>();
        if (CalendarReader.Read(input?.TimeZone, input?.Week, input?.Days, problems) is null)
        {
            return Result.Failure<CalendarDto>([.. problems.Select(problem => WorkflowErrors.Calendar.Invalid with { Message = problem })]);
        }

        var now = runner.Now;
        var week = CalendarReader.Json(input!.Week);
        var days = CalendarReader.Json(input.Days);
        var calendar = await store.FindCalendarAsync(owner, code, cancellationToken);
        if (calendar is null)
        {
            calendar = new CalendarRecord(owner, code, input.TimeZone!, week, days, now) { UpdatedBy = by };
            store.Add(calendar);
        }
        else
        {
            calendar.TimeZone = input.TimeZone!;
            calendar.Week = week;
            calendar.Days = days;
            calendar.UpdatedAt = now;
            calendar.UpdatedBy = by;
            calendar.RowVersion++;
        }

        await runner.SaveAsync(cancellationToken);
        return Of(calendar);
    }

    /// <summary>A bad owner or scope, as <paramref name="invalid"/> (the setting's or the calendar's code) on its field.</summary>
    private static Error? Refuse(string owner, string scope, Error invalid)
    {
        if (owner != Setting.Any && !DefinitionFormats.IsClientCode(owner))
        {
            return invalid with { Field = "owner", Message = "The owner is a client system's code, or * for every one." };
        }

        return scope != Setting.Any && !DefinitionFormats.IsScope(scope)
            ? invalid with { Field = "scope", Message = "The scope is not valid." }
            : null;
    }

    private static SettingDto Of(Setting setting)
    {
        using var value = JsonDocument.Parse(setting.Value);
        return new SettingDto(setting.Owner, setting.Key, setting.Scope, value.RootElement.Clone(), setting.UpdatedAt, setting.UpdatedBy);
    }

    private static CalendarDto Of(CalendarRecord calendar) => new(
        calendar.Owner, calendar.Code, calendar.TimeZone, CalendarReader.Map(calendar.Week), CalendarReader.Map(calendar.Days), calendar.UpdatedAt, calendar.UpdatedBy);
}
