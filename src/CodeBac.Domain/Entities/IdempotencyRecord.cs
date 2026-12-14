using CodeBac.Domain.Common;

namespace CodeBac.Domain.Entities;

public class IdempotencyRecord : BaseEntity
{
    public string Scope { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string RequestHash { get; set; } = string.Empty;
    public int StatusCode { get; set; }
    public string ResponseBody { get; set; } = string.Empty;
}

