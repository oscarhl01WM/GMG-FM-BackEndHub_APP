namespace Hub.Models.Students;

public enum StudentCacheComponentState { Missing, Available, Excluded, Error }

/// <summary>Últimos valores CRM asociados a una generación concreta de identidad.</summary>
public sealed class StudentCrmCacheRecord
{
    private StudentCrmCacheRecord() { }

    public StudentCrmCacheRecord(Guid studentId, long associationGeneration, string contactIdAtFetch)
    {
        if (studentId == Guid.Empty) throw new ArgumentException("La identidad local es obligatoria.", nameof(studentId));
        if (associationGeneration < 0) throw new ArgumentOutOfRangeException(nameof(associationGeneration));
        ArgumentException.ThrowIfNullOrWhiteSpace(contactIdAtFetch);
        StudentId = studentId;
        AssociationGeneration = associationGeneration;
        ContactIdAtFetch = contactIdAtFetch;
    }

    public Guid StudentId { get; private set; }
    public long AssociationGeneration { get; private set; }
    public string ContactIdAtFetch { get; private set; } = null!;
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Identification { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? State { get; set; }
    public string? Pipeline { get; set; }
    public string? TechnicalSpecialty { get; set; }
    public string? Specialty { get; set; }
    public string? CoordinatorId { get; set; }
    public string? Period { get; set; }
    public bool PeriodRead { get; set; }
    public DateTimeOffset? PeriodFetchedAtUtc { get; set; }
    public DateTimeOffset? PeriodLastFailureAtUtc { get; set; }
    public string? PeriodFailureCategory { get; set; }
    public bool? Archived { get; set; }
    public DateTimeOffset? DealFetchedAtUtc { get; set; }
    public DateTimeOffset? ContactFetchedAtUtc { get; set; }
    public StudentCacheComponentState DealState { get; set; }
    public StudentCacheComponentState ContactState { get; set; }
    public DateTimeOffset? DealLastFailureAtUtc { get; set; }
    public DateTimeOffset? ContactLastFailureAtUtc { get; set; }
    public string? DealFailureCategory { get; set; }
    public string? ContactFailureCategory { get; set; }

    public bool Matches(StudentRecord student)
    {
        ArgumentNullException.ThrowIfNull(student);
        return StudentId == student.Id && AssociationGeneration == student.AssociationGeneration
            && string.Equals(ContactIdAtFetch, student.HubspotContactId, StringComparison.Ordinal);
    }

    /// <summary>Impide que respuestas tardías borren o alteren un éxito ya publicado.</summary>
    public bool DoesNotRegressFrom(StudentCrmCacheRecord previous)
    {
        ArgumentNullException.ThrowIfNull(previous);
        if (StudentId != previous.StudentId || AssociationGeneration != previous.AssociationGeneration ||
            !string.Equals(ContactIdAtFetch, previous.ContactIdAtFetch, StringComparison.Ordinal)) return false;
        if (previous.ContactFetchedAtUtc is { } contact &&
            (ContactFetchedAtUtc is null || ContactFetchedAtUtc < contact ||
             (ContactFetchedAtUtc == contact && (ContactState != previous.ContactState || FirstName != previous.FirstName ||
              LastName != previous.LastName || Identification != previous.Identification || Email != previous.Email || Phone != previous.Phone))))
            return false;
        if (previous.PeriodRead && !PeriodRead) return false;
        if (previous.PeriodFetchedAtUtc is { } period &&
            (PeriodFetchedAtUtc is null || PeriodFetchedAtUtc < period ||
             (PeriodFetchedAtUtc == period && (PeriodRead != previous.PeriodRead || Period != previous.Period))))
            return false;
        if (previous.DealFetchedAtUtc is { } deal &&
            (DealFetchedAtUtc is null || DealFetchedAtUtc < deal ||
             (DealFetchedAtUtc == deal && (DealState != previous.DealState || State != previous.State || Pipeline != previous.Pipeline ||
              TechnicalSpecialty != previous.TechnicalSpecialty || Specialty != previous.Specialty ||
              CoordinatorId != previous.CoordinatorId || Archived != previous.Archived))))
            return false;
        return true;
    }
}
