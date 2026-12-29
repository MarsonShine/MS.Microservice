using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace MS.Microservice.Lab.Application.Commands
{
    public class UserModifyCommand
    {
        private readonly string _encodedPassword;

        [JsonConstructor]
        public UserModifyCommand(string account, string userName, string passowrd, string telephone, string email, List<RoleDto> roles)
        {
            Account = account;
            UserName = userName;
            _encodedPassword = passowrd ?? string.Empty;
            Telephone = telephone;
            Email = email;
            Roles = roles;
        }

        /// <summary>
        /// 账号（必填）
        /// </summary>
        [JsonInclude]
        public string Account
        {
            get; private set;
        }

        /// <summary>
        /// 名称（选填，不填不更新）
        /// </summary>
        [JsonInclude]
        public string UserName
        {
            get; private set;
        }
        /// <summary>读取解码后的密码。请求中的 passowrd 字段使用 Base64 编码，留空则保留原密码。</summary>
        [JsonConverter(typeof(UserCommandPasswordConverter))]
        public string Passowrd => Encoding.UTF8.GetString(Convert.FromBase64String(_encodedPassword));

        /// <summary>
        /// 电话（选填，不填不更新）
        /// </summary>
        [JsonInclude]
        public string Telephone
        {
            get; private set;
        }

        /// <summary>
        /// 邮箱（选填，不填不更新）
        /// </summary>
        [JsonInclude]
        public string Email
        {
            get; private set;
        }

        /// <summary>
        /// 提交完整角色集合。空列表表示移除全部角色，省略或传入 null 会拒绝本次修改。
        /// </summary>
        [JsonInclude]
        public List<RoleDto> Roles
        {
            get; private set;
        }
    }
}
