using System.Collections.Generic;
using System.Text;
using System.Text.Json.Serialization;

namespace MS.Microservice.Lab.Application.Commands
{
    public class UserCreatedCommand
    {
        private readonly string _encodedPassword;

        [JsonConstructor]
        public UserCreatedCommand(string account, string userName, string passowrd, string telephone, string email, List<RoleDto> roles)
        {
            Account = account;
            UserName = userName;
            _encodedPassword = passowrd ?? string.Empty;
            Telephone = telephone;
            Email = email;
            Roles = roles ?? new List<RoleDto>();
        }

        /// <summary>
        /// 账号
        /// </summary>
        [JsonInclude]
        public string Account
        {
            get; private set;
        }
        /// <summary>
        /// 用户名称
        /// </summary>
        [JsonInclude]
        public string UserName
        {
            get; private set;
        }
        /// <summary>读取解码后的密码。请求中的 passowrd 字段使用 Base64 编码。</summary>
        [JsonConverter(typeof(UserCommandPasswordConverter))]
        public string Passowrd => Encoding.UTF8.GetString(Convert.FromBase64String(_encodedPassword));

        /// <summary>
        /// 电话
        /// </summary>
        [JsonInclude]
        public string Telephone
        {
            get; private set;
        }
        /// <summary>
        /// 邮箱
        /// </summary>
        [JsonInclude]
        public string Email
        {
            get; private set;
        }
        /// <summary>
        /// 角色
        /// </summary>
        [JsonInclude]
        public List<RoleDto> Roles
        {
            get; private set;
        }
    }

    public class RoleDto
    {
        public int Id
        {
            get; set;
        }
        public string? Name
        {
            get; set;
        }
    }
}
