using Ledger.Api.Domain;

namespace Ledger.Api.Contracts;

public record ImportResponse(Guid Id, int EntryCount, DateTimeOffset CreatedAt)
{
    public static ImportResponse From(Import i) => new(i.Id, i.EntryCount, i.CreatedAt);
}
