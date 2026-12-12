using BB.Domain;
using Inventory.Domain.Errors;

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
            errors.Add(InventoryErrorCodes.PurgeMessages.OlderThanDays.OutOfRange.ToError(
                ("min", PurgeMessagesCommand.MinOlderThanDays), ("max", PurgeMessagesCommand.MaxOlderThanDays)));
        }

        if (command.BatchSize is < PurgeMessagesCommand.MinBatchSize or > PurgeMessagesCommand.MaxBatchSize)
        {
            errors.Add(InventoryErrorCodes.PurgeMessages.BatchSize.OutOfRange.ToError(
                ("min", PurgeMessagesCommand.MinBatchSize), ("max", PurgeMessagesCommand.MaxBatchSize)));
        }

        return errors.Count == 0 ? Result.Success() : Result.Failure([.. errors]);
    }
}
