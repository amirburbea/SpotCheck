using Npgsql;
using SpotCheck.Core;
using SpotCheck.Core.Abstractions;
using SpotCheck.Data;
using Xunit;

namespace SpotCheck.Core.Tests;

public sealed class PostgresIntegrationTests
{
    private const string ConnStr = "Host=localhost;Port=5432;Database=spotcheck;Username=spotcheck;Password=changeme";

    [Fact]
    public void GeoMath_DistanceMeters_IsAccurateForShortHop()
    {
        // ~111 m per 0.001 deg latitude
        double dist = GeoMath.DistanceMeters(37.7858, -122.3924, 37.7868, -122.3924);
        Assert.InRange(dist, 105.0, 115.0);
    }

    [Fact]
    public async Task SharedGym_GpsPinning_AndTemporalPeriodConstraints_WorkEndToEnd()
    {
        await using NpgsqlDataSource ds = new NpgsqlDataSourceBuilder(ConnStr).Build();

        PostgresAccountRepository accounts = new(ds);
        PostgresGymRepository gyms = new(ds);
        PostgresWorkoutRepository workouts = new(ds);

        Guid userA = Guid.NewGuid();
        Guid userB = Guid.NewGuid();
        await accounts.EnsureAccountAsync(userA, $"test:{userA:N}", "Alice");
        await accounts.EnsureAccountAsync(userB, $"test:{userB:N}", "Bob");

        // Use unique coordinates per run so repeated runs against a persistent dev DB stay isolated.
        double lat = 10.0 + (Random.Shared.NextDouble() * 40.0);
        double lon = -120.0 + (Random.Shared.NextDouble() * 40.0);

        GymRecord shared = await gyms.CreateGymAsync(userA, "One Rincon Gym", "hub", $"SSID-{userA:N}"[..16], null, null, 150, null);
        GymRecord priv = await gyms.CreateGymAsync(userA, "Secret Garage", "private", null, null, null, 150, null);

        try
        {
            // User B sees shared hub gym, NOT User A's private gym
            IReadOnlyList<GymRecord> bGyms = await gyms.ListVisibleGymsAsync(userB);
            Assert.Contains(bGyms, g => g.GymId == shared.GymId);
            Assert.DoesNotContain(bGyms, g => g.GymId == priv.GymId);

            // 2. Late GPS pinning + Haversine auto-match
            Assert.True(await gyms.PinGymLocationAsync(shared.GymId, userA, lat, lon, 150));
            GymRecord? gpsMatch = await gyms.FindBestMatchAsync(userB, wifiSsid: null, latitude: lat + 0.0002, longitude: lon);
            Assert.NotNull(gpsMatch);
            Assert.Equal(shared.GymId, gpsMatch!.GymId);

            // 3. Shared equipment + out-of-order status update by User B (and User B cannot touch User A's private gym)
            GymEquipmentRecord? rack = await gyms.AddEquipmentAsync(shared.GymId, "barbell_rack", "Squat Rack #1", 1, userA, null);
            Assert.NotNull(rack);
            Assert.Null(await gyms.AddEquipmentAsync(priv.GymId, "barbell_rack", "Intruder Rack", 1, userB, null));
            Assert.True(await gyms.UpdateEquipmentStatusAsync(rack!.EquipmentId, "out_of_order", userB, "J-cup bent"));
            IReadOnlyList<GymEquipmentRecord> equip = await gyms.ListEquipmentAsync(shared.GymId, userB);
            Assert.Contains(equip, e => e.EquipmentId == rack.EquipmentId && e.Status == "out_of_order" && e.UpdatedByAccountId == userB);

            // 4. PostgreSQL 18 WITHOUT OVERLAPS + PERIOD FK temporal workout -> set -> reps
            DateTimeOffset t0 = DateTimeOffset.UtcNow.AddMinutes(-20);
            await workouts.OpenSessionAsync(userA, t0, shared.GymId);

            CompletedSetPayload set1 = new(
                AccountId: userA,
                SessionStart: t0,
                SetStart: t0.AddMinutes(2),
                SetEnd: t0.AddMinutes(3),
                ExerciseId: "back_squat",
                WeightKg: 100m,
                TargetReps: 5,
                Rpe: 8.0m,
                CameraCount: 2,
                MetricsSummaryJson: """{"avgDepth":88.5}""",
                Reps:
                [
                    new CompletedRepPayload(t0.AddMinutes(2).AddSeconds(5), t0.AddMinutes(2).AddSeconds(9), 1, 2000, 1200, 88m, 168m, 0.94m, "[]"),
                    new CompletedRepPayload(t0.AddMinutes(2).AddSeconds(11), t0.AddMinutes(2).AddSeconds(15), 2, 2100, 1300, 89m, 167m, 0.92m, "[]"),
                ]);
            await workouts.CommitCompletedSetAsync(set1);

            // Overlapping set for the same account must be rejected natively by Postgres 18 WITHOUT OVERLAPS
            CompletedSetPayload overlapping = set1 with { SetStart = t0.AddMinutes(2).AddSeconds(30), SetEnd = t0.AddMinutes(3).AddSeconds(30), Reps = [] };
            await Assert.ThrowsAsync<PostgresException>(() => workouts.CommitCompletedSetAsync(overlapping));

            await workouts.CompleteSessionAsync(userA, t0, t0.AddMinutes(15), """{"totalSets":1}""");
        }
        finally
        {
            await using NpgsqlConnection conn = await ds.OpenConnectionAsync();
            await using NpgsqlBatch batch = new(conn)
            {
                BatchCommands =
                {
                    new NpgsqlBatchCommand("DELETE FROM exercise_rep WHERE account_id = $1 OR account_id = $2;") { Parameters = { new() { Value = userA }, new() { Value = userB } } },
                    new NpgsqlBatchCommand("DELETE FROM exercise_set WHERE account_id = $1 OR account_id = $2;") { Parameters = { new() { Value = userA }, new() { Value = userB } } },
                    new NpgsqlBatchCommand("DELETE FROM workout_session WHERE account_id = $1 OR account_id = $2;") { Parameters = { new() { Value = userA }, new() { Value = userB } } },
                    new NpgsqlBatchCommand("DELETE FROM gym WHERE gym_id = $1 OR gym_id = $2;") { Parameters = { new() { Value = shared.GymId }, new() { Value = priv.GymId } } },
                    new NpgsqlBatchCommand("DELETE FROM account WHERE account_id = $1 OR account_id = $2;") { Parameters = { new() { Value = userA }, new() { Value = userB } } },
                }
            };
            await batch.ExecuteNonQueryAsync();
        }
    }
}
