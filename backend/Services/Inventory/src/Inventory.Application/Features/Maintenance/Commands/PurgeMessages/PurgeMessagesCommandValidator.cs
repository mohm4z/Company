using BB.Domain;

namespace Inventory.Application.Features.Maintenance.Commands.PurgeMessages;

/// <summary>Validates <see cref="PurgeMessagesCommand"/> input: both values within their ranges.</summary>
public static class PurgeMessagesCommandValidator
{
    public static Result Validate(PurgeMessagesCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        List<Error> errors = [];
        if (command.OlderThanDays is < PurgeMessagesCommand.MinOlderThanDays or > PurgeMessagesCommand.MaxOlderThanDays)
        {
            errors.Add(Error.Validation(
                "PurgeMessages.OlderThanDays",
                $"OlderThanDays must be between {PurgeMessagesCommand.MinOlderThanDays} and {PurgeMessagesCommand.MaxOlderThanDays}.",
                nameof(PurgeMessagesCommand.OlderThanDays)));
        }

        if (command.BatchSize is < PurgeMessagesCommand.MinBatchSize or > PurgeMessagesCommand.MaxBatchSize)
        {
            errors.Add(Error.Validation(
                "PurgeMessages.BatchSize",
                $"BatchSize must be between {PurgeMessagesCommand.MinBatchSize} and {PurgeMessagesCommand.MaxBatchSize}.",
                nameof(PurgeMessagesCommand.BatchSize)));
        }

        return errors.Count == 0 ? Result.Success() : Result.Failure([.. errors]);
    }
}
