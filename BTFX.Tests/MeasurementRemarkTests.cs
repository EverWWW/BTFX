using BTFX.Common;
using BTFX.Models;
using BTFX.Services.Implementations;
using ToolHelper.Database.Configuration;
using ToolHelper.Database.Sqlite;
using Xunit;

namespace BTFX.Tests;

public sealed class MeasurementRemarkTests
{
    [Fact]
    public async Task SavesAndClearsRemarkWithoutChangingMeasurementData()
    {
        var root = Directory.CreateTempSubdirectory("btfx-remark-");
        SqliteSugarHelper CreateDatabase() => new(new SqliteSugarOptions
        {
            DatabasePath = Path.Combine(root.FullName, "test.db"),
            EnableSqlLog = false
        });

        try
        {
            using var db = CreateDatabase();
            db.CreateTables(typeof(MeasurementRecord));
            var updatedAt = new DateTime(2020, 1, 1);
            var completedId = (int)await db.InsertReturnIdentityAsync(new MeasurementRecord
            {
                PatientId = 1,
                OperatorId = 1,
                MeasurementName = "Original name",
                Status = MeasurementStatus.Completed,
                SideVideoPath = "side.mp4",
                Remark = "Before",
                UpdatedAt = updatedAt
            });
            var activeId = (int)await db.InsertReturnIdentityAsync(new MeasurementRecord
            {
                PatientId = 1,
                OperatorId = 1,
                Status = MeasurementStatus.InProgress,
                Remark = "Locked"
            });
            var service = new MeasurementService(CreateDatabase);

            Assert.True(await service.UpdateMeasurementRemarkAsync(completedId, "After"));
            var saved = Assert.IsType<MeasurementRecord>(await db.GetByIdAsync<MeasurementRecord>(completedId));
            Assert.Equal("After", saved.Remark);
            Assert.Equal("Original name", saved.MeasurementName);
            Assert.Equal(MeasurementStatus.Completed, saved.Status);
            Assert.Equal("side.mp4", saved.SideVideoPath);
            Assert.True(saved.UpdatedAt > updatedAt);

            Assert.True(await service.UpdateMeasurementRemarkAsync(completedId, string.Empty));
            Assert.Equal(string.Empty, (await db.GetByIdAsync<MeasurementRecord>(completedId))?.Remark);
            Assert.False(await service.UpdateMeasurementRemarkAsync(activeId, "Not saved"));
            Assert.Equal("Locked", (await db.GetByIdAsync<MeasurementRecord>(activeId))?.Remark);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
