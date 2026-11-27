using SqlSugar;

namespace RanScheduler.Core.Db.Migrations
{
    /// <summary>
    /// 一条 schema 迁移：版本号唯一、递增，<see cref="Apply"/> 必须幂等。
    /// </summary>
    /// <param name="Version">版本号（从 1 开始）</param>
    /// <param name="Name">给人看的名字，写进 schema_migrations</param>
    /// <param name="Apply">执行迁移的委托</param>
    public sealed record SchemaMigration(int Version, string Name, Action<ISqlSugarClient> Apply);

    /// <summary>
    /// schema_migrations 表：已应用的版本。
    /// </summary>
    [SugarTable("schema_migrations")]
    public class SchemaMigrationEntity
    {
        [SugarColumn(IsPrimaryKey = true, ColumnName = "version")]
        public long Version { get; set; }

        [SugarColumn(ColumnName = "name", Length = 200)]
        public string Name { get; set; } = string.Empty;

        [SugarColumn(ColumnName = "applied_at")]
        public DateTime AppliedAt { get; set; }
    }
}
