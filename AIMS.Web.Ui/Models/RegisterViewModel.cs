using System.ComponentModel.DataAnnotations;
using AIMS.Web.Ui.Validation;

namespace AIMS.Web.Ui.Models
{
    public class RegisterViewModel
    {
        [Required]
        [StringLength(100)]
        [Display(Name = "Full Name")]
        public string DisplayName { get; set; } = string.Empty;

        [Required]
        [StrictEmail]
        public string Email { get; set; } = string.Empty;

        [Required]
        [DataType(DataType.Password)]
        [MinLength(12)]
        public string Password { get; set; } = string.Empty;

        [DataType(DataType.Password)]
        [Display(Name = "Initial Owner setup key")]
        public string? InitialOwnerSetupKey { get; set; }

        [Required]
        [DataType(DataType.Password)]
        [Compare(nameof(Password),
            ErrorMessage = "Passwords do not match.")]
        [Display(Name = "Confirm Password")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }
}
