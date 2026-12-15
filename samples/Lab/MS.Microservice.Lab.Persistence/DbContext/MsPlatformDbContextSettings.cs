namespace MS.Microservice.Persistence.EFCore.DbContext
{
    public class MsPlatformDbContextSettings
    {
        public const string SectionName = "FzPlatformDbContextSettings";

        /// <summary>
        /// 自动开启时间追踪，实体更新时，自动更新时间字段，详见<see cref="ICreatedAt"/>以及<seealso cref="IUpdatedAt"/>
        /// </summary>
        public string AutoTimeTracker { get; set; } = "Disabled";

        /// <summary>
        /// 是否开启软删除
        /// </summary>
        public bool EnabledSoftDeleted { get; set; } = true;

        /// <summary>
        /// 是否在 EF Core 日志中包含实体值和 SQL 参数。仅用于受控的本地开发环境。
        /// </summary>
        public bool EnableSensitiveDataLogging
        {
            get; set;
        }

        internal bool EnabledAutoTimeTracker() => AutoTimeTracker == "Enabled";
    }
}
