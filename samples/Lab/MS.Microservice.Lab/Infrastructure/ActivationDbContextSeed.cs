using MS.Microservice.Domain.Aggregates.IdentityModel;
using MS.Microservice.Domain.Consts;
using MS.Microservice.Persistence.EFCore.DbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using Action = MS.Microservice.Domain.Aggregates.IdentityModel.Action;

namespace MS.Microservice.Lab.Infrastructure
{
    public class ActivationDbContextSeed
    {
        public async Task SeedAsync(ActivationDbContext context, [NotNull] IWebHostEnvironment env, [AllowNull] ILogger<ActivationDbContext> logger)
        {
            if (!env.IsDevelopment() || await context.Roles.AnyAsync() || await context.Actions.AnyAsync())
            {
                return;
            }

            // Only seed an empty, explicitly migrated development database.
            var roles = new Role[]
            {
                new Role("Administrator", "管理员"), //1
                new Role("SettingManager", "配置管理员"), //2
                new Role("BusinessManager", "商务"), //3
                new Role("ProductManager", "产品"), //4
                new Role("Service", "客服"), //5
                new Role("FinancialManager", "财务"), //6
                new Role("ExternalStaff", "外部人员"), //7
            };

            var acts = new Action[]
            {
                new Action("创建批次", "ActivateBatch/Create"), //1
                new Action("启用禁用", "ActivateBatch/Enable"), //2
                new Action("批次码更新","ActivateBatch/Update"), //3
                new Action("批次列表", "ActivateBatch/List"), //4
                new Action("批次详情", "ActivateBatch/Get"), //5
                new Action("批次码追加", "ActivateBatch/Append"), //6
                new Action("外部人员查询激活记录", "ActivateBatch/ExternalList"), //7
                new Action("外部人员查询激活详情", "ActivateBatch/ExternalDetail"), //8

                new Action("商品列表", "Merchandise/GetList"), //9
                new Action("商品明细", "Merchandise/Get"), //10
                new Action("创建商品", "Merchandise/Create"), //11

                new Action("用户授权",LabPermissions.ReadPermissions), //12
                new Action("用户列表",LabPermissions.ReadUsers), //13
                new Action("修改用户",LabPermissions.UpdateUsers), //14
                new Action("创建用户", LabPermissions.CreateUsers), //15

                new Action("系统日志","Log/List"), //16

                new Action("激活码记录列表", "ActivateCode/UsedList"), //17
                new Action("激活码设备列表", "ActivateCode/UsedActivateCodeDeviceList"), //18
                new Action("导出excel", "ActivateCode/Export"), //19
                new Action("外部查询出版社权限", "ActivateBatch/ExternalPublisher"), //20
            };

            // Indices refer to the definitions above. EF assigns the database keys.
            int[][] grants =
            [
                [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19],
                [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19],
                [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 17, 18, 19],
                [4, 5, 7, 8, 9, 10, 12, 17, 18, 19],
                [4, 5, 7, 8, 12, 17, 18],
                [4, 5, 7, 8, 9, 10, 12, 17, 18],
                [7, 8, 12],
            ];
            for (int i = 0; i < roles.Length; i++)
            {
                foreach (var number in grants[i])
                {
                    roles[i].Actions.Add(acts[number - 1]);
                }
            }

            context.Roles.AddRange(roles);
            context.Actions.AddRange(acts);
            await context.SaveChangesAsync();
        }
    }
}
