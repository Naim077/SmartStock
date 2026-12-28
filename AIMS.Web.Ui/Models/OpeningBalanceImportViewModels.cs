using System.ComponentModel.DataAnnotations;

namespace AIMS.Web.Ui.Models;

public sealed class OpeningBalanceImportViewModel
{
    [Required]
    public IFormFile? File { get; set; }
}

public sealed class OpeningBalanceImportRowViewModel
{
    public int SourceRowNumber { get; set; }
    public string Type { get; set; } = string.Empty;
    public long PartyId { get; set; }
    public string PartyName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string SourceReference { get; set; } = string.Empty;
    public List<string> Errors { get; set; } = new();
}

public sealed class OpeningBalanceImportPreviewViewModel
{
    public long ImportBatchId { get; set; }
    public string SourceName { get; set; } = string.Empty;
    public string ValidationStatus { get; set; } = string.Empty;
    public int SourceRowCount { get; set; }
    public bool IsConfirmed { get; set; }
    public List<OpeningBalanceImportRowViewModel> Rows { get; set; } = new();
    public int ValidCount => Rows.Count(x => x.Errors.Count == 0);
    public int ErrorCount => Rows.Sum(x => x.Errors.Count);
}
