using System.ComponentModel.DataAnnotations;
using AIMS.Web.Ui.Validation;

namespace AIMS.Web.Ui.Models
{
    public class LoginViewModel
    {
        [Required]
        [StrictEmail]
        public string Email { get; set; } = string.Empty;

        [Required]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        [Display(Name = "Remember me")]
        public bool RememberMe { get; set; }
    }
}
