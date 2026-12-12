// The error catalog tool: docs/plans/ERROR-HANDLING-PLAN.md §4. `dotnet run --project backend/Tools/ErrorCatalog -- help`.
return ErrorCatalog.Commands.Run(args, Console.Out, Console.Error);
