using CloudSharp.Core.Common.Errors;

namespace CloudSharp.Infrastructure.Persistence.Transactions;

internal sealed class TrashOperationConflictError()
    : CloudSharpError(new ErrorDefinition(ErrorCodes.Trash.OperationConflict),
        "An active operation already exists for this target.")
{
    internal static bool IsActiveConstraint(string? name) =>
        name is "ux_trash_operations_active_file" or "ux_trash_operations_active_folder";
}
