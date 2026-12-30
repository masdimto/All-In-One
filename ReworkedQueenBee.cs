using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using TerrariaApi.Server;

namespace ReworkQueenBee
{
    [ApiVersion(2, 1)]
    public class ReworkQueenBee : TerrariaPlugin
    {
        public override string Name => "ReworkQueenBee";
        public override string Author => "Kamu";
        public override string Description => "Queen Bee Rework: Wall Crash Dash, Dynamic Orbit Summon & BZZT Sniper Stinger Barrage";
        public override Version Version => new Version(1, 1, 0);

        // ==========================================
        // 1. PENGATURAN DASH (Fase ai[0] == 0f)
        // ==========================================
        private const float WallCrashSpeed = 19f;         // Kecepatan dash saat Wall Crash
        private const uint WallCrashTimeoutTicks = 110;   // ~1.8 detik pengaman kalau tidak ada dinding solid
        private const int BeesPerCrash = 3;               // Jumlah lebah yang keluar tiap menabrak blok

        // ==========================================
        // 2. PENGATURAN ORBIT (Fase Summon ai[0] == 1f)
        // ==========================================
        private const float OrbitRadius = 220f;           // ~14 tiles dari pemain
        private const float MinOrbitSpeed = 0.04f;        // Kecepatan putar saat HP 100%
        private const float MaxOrbitSpeed = 0.10f;        // Kecepatan putar saat HP mendekati 0%
        private const int SyncIntervalTicks = 2;          // Kirim paket posisi tiap 2 tick biar mulus

        // ==========================================
        // 3. PENGATURAN SNIPER BARRAGE (Fase Stinger ai[0] == 3f)
        // ==========================================
        private const int StingerDamage = 10;             // ~20 Normal | ~40 Expert | ~60 Master
        private const float StingerSpeed = 14f;           // Lebih cepat dari stinger biasa
        private const uint LockOnDurationTicks = 35;      // ~0.58 detik waktu "BZZT!" sebelum menembak
        private const uint ShotDelayTicks = 6;            // Jeda antar peluru dalam 1 rentetan (0.1 detik)
        private const uint MaxBurstCooldownTicks = 3 * 60;// Jeda antar lock-on di HP 100% (3 detik)
        private const uint MinBurstCooldownTicks = 90;    // Jeda antar lock-on di HP 0% (1.5 detik)

        // State Umum & Dash Wall Crash
        private readonly bool[] wasDashPhase = new bool[Main.maxNPCs];
        private readonly int[] dashCount = new int[Main.maxNPCs];
        private readonly int[] wallCrashStep = new int[Main.maxNPCs]; // 0 = tidak aktif, 1 = crash pertama, 2 = crash balik arah
        private readonly Vector2[] crashDir = new Vector2[Main.maxNPCs];
        private readonly uint[] crashStartTick = new uint[Main.maxNPCs];
        private readonly float[] lastVelX = new float[Main.maxNPCs];

        // State Orbit
        private readonly bool[] isOrbiting = new bool[Main.maxNPCs];
        private readonly float[] orbitAngle = new float[Main.maxNPCs];

        // State Sniper Barrage
        private readonly bool[] isLockingOn = new bool[Main.maxNPCs];
        private readonly uint[] lockOnFireTick = new uint[Main.maxNPCs];
        private readonly Vector2[] lockedTargetPos = new Vector2[Main.maxNPCs];
        private readonly int[] burstShotsLeft = new int[Main.maxNPCs];
        private readonly uint[] nextShotTick = new uint[Main.maxNPCs];
        private readonly uint[] nextBurstTick = new uint[Main.maxNPCs];

        public ReworkQueenBee(Main game) : base(game) { }

        public override void Initialize()
        {
            ServerApi.Hooks.GamePostUpdate.Register(this, OnGameUpdate);
            Console.WriteLine("[ReworkQueenBee] Plugin aktif!");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                ServerApi.Hooks.GamePostUpdate.Deregister(this, OnGameUpdate);
            base.Dispose(disposing);
        }

        private void ResetState(int idx)
        {
            wasDashPhase[idx] = false;
            dashCount[idx] = 0;
            wallCrashStep[idx] = 0;
            crashDir[idx] = Vector2.Zero;
            crashStartTick[idx] = 0;
            lastVelX[idx] = 0f;

            isOrbiting[idx] = false;
            orbitAngle[idx] = 0f;

            isLockingOn[idx] = false;
            lockOnFireTick[idx] = 0;
            lockedTargetPos[idx] = Vector2.Zero;
            burstShotsLeft[idx] = 0;
            nextShotTick[idx] = 0;
            nextBurstTick[idx] = 0;
        }

        private void SendCombatText(string text, Color color, Vector2 position)
        {
            NetMessage.SendData(
                119, -1, -1,
                NetworkText.FromLiteral(text),
                (int)color.PackedValue,
                position.X,
                position.Y
            );
        }

        private void SpawnBees(NPC boss, int count)
        {
            for (int b = 0; b < count; b++)
            {
                int beeIdx = NPC.NewNPC(
                    null,
                    (int)boss.Center.X + Main.rand.Next(-20, 21),
                    (int)boss.Center.Y + Main.rand.Next(-20, 21),
                    NPCID.Bee
                );

                if (beeIdx >= 0 && beeIdx < Main.maxNPCs)
                {
                    Main.npc[beeIdx].velocity = new Vector2(Main.rand.Next(-40, 41) / 10f, Main.rand.Next(-40, 41) / 10f);
                    NetMessage.SendData(23, -1, -1, null, beeIdx);
                }
            }
        }

        private float GetDynamicOrbitSpeed(float hpRatio)
        {
            float progress = MathHelper.Clamp(1f - hpRatio, 0f, 1f);
            return MathHelper.Lerp(MinOrbitSpeed, MaxOrbitSpeed, progress);
        }

        private uint GetDynamicBurstCooldown(float hpRatio)
        {
            float progress = MathHelper.Clamp(1f - hpRatio, 0f, 1f);
            return (uint)MathHelper.Lerp(MaxBurstCooldownTicks, MinBurstCooldownTicks, progress);
        }

        private int GetDynamicBurstCount(float hpRatio)
        {
            // HP 100% -> 3 stinger | HP tipis -> sampai 6 stinger
            float progress = MathHelper.Clamp(1f - hpRatio, 0f, 1f);
            return (int)Math.Round(MathHelper.Lerp(3f, 6f, progress));
        }

        private void FireSniperStinger(NPC boss, Vector2 targetPos)
        {
            Vector2 dir = targetPos - boss.Center;
            if (dir.LengthSquared() < 1f) dir = new Vector2(1f, 0f);
            dir.Normalize();

            int projIdx = Projectile.NewProjectile(
                null,
                boss.Center.X,
                boss.Center.Y,
                dir.X * StingerSpeed,
                dir.Y * StingerSpeed,
                ProjectileID.Stinger,
                StingerDamage,
                1f,
                Main.myPlayer
            );

            if (projIdx >= 0 && projIdx < Main.maxProjectiles)
            {
                NetMessage.SendData(27, -1, -1, null, projIdx);
            }
        }

        private void SyncNPC(int idx, NPC npc)
        {
            if (Main.GameUpdateCount % SyncIntervalTicks == 0)
            {
                npc.netUpdate = true;
                NetMessage.SendData(23, -1, -1, null, idx);
            }
        }

        // Ganti gerakan asli bos dengan gerakan kita (dijalankan setelah AI asli)
        private void Gerakkan(NPC npc, Vector2 kecepatan)
        {
            npc.position += kecepatan - npc.velocity;
            npc.velocity = kecepatan;
        }

        private void OnGameUpdate(EventArgs args)
        {
            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC npc = Main.npc[i];
                if (npc == null || !npc.active || npc.type != NPCID.QueenBee)
                {
                    ResetState(i);
                    continue;
                }

                npc.TargetClosest(true);
                if (npc.target < 0 || npc.target >= Main.maxPlayers) continue;
                Player target = Main.player[npc.target];
                if (target == null || !target.active || target.dead) continue;

                float hpRatio = (float)npc.life / Math.Max(1, npc.lifeMax);

                bool isDashPhase = Math.Abs(npc.ai[0] - 0f) < 0.01f;
                bool isStingerPhase = Math.Abs(npc.ai[0] - 3f) < 0.01f;
                bool isSummonPhase = Math.Abs(npc.ai[0] - 1f) < 0.01f;

                // =========================================================
                // 1. FASE DASH (ai[0] == 0f): Wall Crash di Dash ke-2
                // =========================================================
                if (isDashPhase || wallCrashStep[i] > 0)
                {
                    if (!wasDashPhase[i])
                    {
                        wasDashPhase[i] = true;
                        dashCount[i] = 0;
                        wallCrashStep[i] = 0;
                        lastVelX[i] = npc.velocity.X;
                    }

                    // Jika Wall Crash belum aktif, pantau jumlah dash dari pergantian arah kecepatan X
                    if (wallCrashStep[i] == 0)
                    {
                        if (Math.Abs(npc.velocity.X) > 7f && Math.Sign(npc.velocity.X) != Math.Sign(lastVelX[i]))
                        {
                            dashCount[i]++;
                            lastVelX[i] = npc.velocity.X;

                            // Begitu masuk dash ke-2, ambil alih untuk Wall Crash #1
                            if (dashCount[i] >= 2)
                            {
                                wallCrashStep[i] = 1;
                                float dirX = target.Center.X >= npc.Center.X ? 1f : -1f;
                                crashDir[i] = new Vector2(dirX, 0f);
                                crashStartTick[i] = Main.GameUpdateCount;
                            }
                        }
                    }
                    else
                    {
                        // Paksa Queen Bee melesat lurus ke arah crashDir
                        Gerakkan(npc, crashDir[i] * WallCrashSpeed);
                        npc.direction = crashDir[i].X >= 0 ? 1 : -1;
                        npc.spriteDirection = npc.direction;
                        SyncNPC(i, npc);

                        // Cek tabrakan dengan solid block di depan Queen Bee (atau timeout)
                        Vector2 checkPos = npc.position + crashDir[i] * 12f;
                        bool hitWall = Collision.SolidCollision(checkPos, npc.width, npc.height);
                        bool timedOut = Main.GameUpdateCount - crashStartTick[i] >= WallCrashTimeoutTicks;

                        if (hitWall || timedOut)
                        {
                            SpawnBees(npc, BeesPerCrash);

                            if (wallCrashStep[i] == 1)
                            {
                                // Berbalik lurus ke arah pemain untuk Wall Crash #2
                                wallCrashStep[i] = 2;
                                Vector2 toPlayer = target.Center - npc.Center;
                                if (toPlayer.LengthSquared() < 1f) toPlayer = -crashDir[i];
                                toPlayer.Normalize();
                                crashDir[i] = toPlayer;
                                crashStartTick[i] = Main.GameUpdateCount;
                                SendCombatText("CRASH!", Color.Orange, new Vector2(npc.Center.X, npc.Top.Y - 24f));
                            }
                            else
                            {
                                // Selesai Wall Crash #2, kembalikan ke siklus berikutnya
                                wallCrashStep[i] = 0;
                                wasDashPhase[i] = false;
                                npc.velocity = Vector2.Zero;
                                npc.ai[0] = 1f; // Lanjut ke Dynamic Orbit (Summon Bees)
                                npc.ai[1] = 0f;
                                npc.ai[2] = 0f;
                                npc.netUpdate = true;
                                NetMessage.SendData(23, -1, -1, null, i);
                            }
                        }

                        // Selama Wall Crash aktif, lewati logika fase lain di bawah
                        continue;
                    }
                }
                else
                {
                    wasDashPhase[i] = false;
                }

                // =========================================================
                // 2. FASE SUMMON LEBAH (ai[0] == 1f): Dynamic Orbit
                // =========================================================
                if (isSummonPhase)
                {
                    isLockingOn[i] = false;
                    burstShotsLeft[i] = 0;

                    if (!isOrbiting[i])
                    {
                        isOrbiting[i] = true;
                        Vector2 offset = npc.Center - target.Center;
                        orbitAngle[i] = (float)Math.Atan2(offset.Y, offset.X);
                    }

                    orbitAngle[i] += GetDynamicOrbitSpeed(hpRatio);

                    Vector2 desiredCenter = target.Center + new Vector2(
                        (float)Math.Cos(orbitAngle[i]) * OrbitRadius,
                        (float)Math.Sin(orbitAngle[i]) * OrbitRadius
                    );

                    Vector2 toTarget = desiredCenter - npc.Center;
                    // Batasi kecepatan biar ngejar, bukan "teleport"
                    Vector2 gerak = toTarget * 0.35f;
                    if (gerak.Length() > 14f)
                    {
                        gerak = Vector2.Normalize(gerak) * 14f;
                    }
                    // Belok pelan-pelan menuju kecepatan itu
                    Gerakkan(npc, Vector2.Lerp(npc.velocity, gerak, 0.15f));

                    SyncNPC(i, npc);
                }
                else
                {
                    isOrbiting[i] = false;
                }

                // =========================================================
                // 3. FASE STINGER (ai[0] == 3f): Diam di Tempat + BZZT Sniper
                // =========================================================
                if (isStingerPhase)
                {
                    // Diam di tempat selama fase Stinger
                    Gerakkan(npc, Vector2.Zero);
                    npc.direction = target.Center.X >= npc.Center.X ? 1 : -1;
                    npc.spriteDirection = npc.direction;
                    SyncNPC(i, npc);

                    // Mulai Lock-On baru jika cooldown selesai
                    if (!isLockingOn[i] && burstShotsLeft[i] == 0 && Main.GameUpdateCount >= nextBurstTick[i])
                    {
                        isLockingOn[i] = true;
                        lockedTargetPos[i] = target.Center;
                        lockOnFireTick[i] = Main.GameUpdateCount + LockOnDurationTicks;

                        SendCombatText("BZZT!", Color.Yellow, new Vector2(npc.Center.X, npc.Top.Y - 24f));
                    }

                    // Saat waktu Lock-On habis, mulai rentetan tembakan!
                    if (isLockingOn[i] && Main.GameUpdateCount >= lockOnFireTick[i])
                    {
                        isLockingOn[i] = false;
                        burstShotsLeft[i] = GetDynamicBurstCount(hpRatio);
                        nextShotTick[i] = Main.GameUpdateCount;
                    }

                    // Tembakkan rentetan Stinger ke titik yang sudah dikunci
                    if (burstShotsLeft[i] > 0 && Main.GameUpdateCount >= nextShotTick[i])
                    {
                        FireSniperStinger(npc, lockedTargetPos[i]);
                        burstShotsLeft[i]--;
                        nextShotTick[i] = Main.GameUpdateCount + ShotDelayTicks;

                        if (burstShotsLeft[i] == 0)
                        {
                            nextBurstTick[i] = Main.GameUpdateCount + GetDynamicBurstCooldown(hpRatio);
                        }
                    }
                }
                else
                {
                    isLockingOn[i] = false;
                    burstShotsLeft[i] = 0;
                }
            }
        }
    }
}
