using FluentValidation;
using MS.Microservice.Lab.Application.Commands;

namespace MS.Microservice.Lab.Application.Validations
{
    public class UserModifyCommandValidator : AbstractValidator<UserModifyCommand>
    {
        public UserModifyCommandValidator()
        {
            RuleFor(p => p.Account).NotEmpty().WithMessage("账号不能为空");
            RuleFor(p => p.Roles).NotNull().WithMessage("必须提交角色列表");
            RuleForEach(p => p.Roles).NotNull().WithMessage("角色不能为空");
            RuleFor(p => p.Passowrd).Password(minLength: 8, maxLength: 20).When(p => p.Passowrd?.Length > 0).WithMessage("密码格式不正确");
            RuleFor(p => p.Telephone).Telephone().When(p => p.Telephone?.Length > 0).WithMessage("手机号码格式不正确");
            RuleFor(p => p.Email).EmailAddress().When(p => p.Email?.Length > 0).WithMessage("邮件格式不正确");
        }
    }
}
