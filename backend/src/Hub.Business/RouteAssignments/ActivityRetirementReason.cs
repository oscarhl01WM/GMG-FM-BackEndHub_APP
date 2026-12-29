using System.Buffers;
using System.Text;

namespace Hub.Business.RouteAssignments;

/// <summary>Valida el motivo opcional contando valores escalares Unicode, no unidades UTF-16.</summary>
public static class ActivityRetirementReason
{
    public const int MaximumScalarValues = 500;

    public static bool IsValid(string? reason)
    {
        if (reason is null) return true;
        var remaining = reason.AsSpan();
        var count = 0;
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out var consumed) != OperationStatus.Done) return false;
            if (++count > MaximumScalarValues) return false;
            remaining = remaining[consumed..];
        }
        return true;
    }
}
