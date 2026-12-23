using System;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.Localization;
using TerrariaApi.Server;

namespace ReworkKingSlime
{
    [ApiVersion(2, 1)]
    public class ReworkKingSlime : TerrariaPlugin
    {
        public override string Name => "ReworkKingSlime";
        public override string Author => "Kamu";
        public override string Description => "King Slime 2-Phase Rework (Diagonal Bouncing SpikedSlimeSpike & Dynamic Cooldown Ruby Crown EyeLaser)";
        public override Version Version => new Version(1, 2, 0);

        // Pengaturan Damage (Base damage: Normal 2x | Expert 4x | Master 6x)
        private const int SpikeDamage = 8;                  // ~16 Normal | ~32 Expert | ~48 Master
        private const int RubyLaserDamage = 10;             // ~20 Normal | ~40 Expert | ~60 Master

        // Pengaturan Cooldown Laser & Pantulan (60 tick = 1 detik)
        private const uint MaxLaserIntervalTicks = 5 * 60;  // 5 detik (saat HP 50%)
        private const uint MinLaserIntervalTicks = 2 * 60;  // 2 detik (batas paling cepat saat HP hampir habis)
        private const int MaxBounces = 2;                   // Maksimal pantulan duri slime

        // State per NPC (Boss)
        private readonly bool[] phase2Triggered = new bool[Main.maxNPCs];
        private readonly bool[] wasFalling = new bool[Main.maxNPCs];
        private readonly uint[] nextLaserTick = new uint[Main.maxNPCs];

        // State untuk pantulan SpikedSlimeSpike
        private readonly bool[] isBouncingSpike = new bool[Main.maxProjectiles];
        private readonly int[] bounceLeft = new int[Main.maxProjectiles];

        public ReworkKingSlime(Main game) : base(game) { }

        public override void Initialize()
        {
            ServerApi.Hooks.GameUpdate.Register(this, OnGameUpdate);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                ServerApi.Hooks.GameUpdate.Deregister(this, OnGameUpdate);
            base.Dispose(disposing);
        }

        private void ResetState(int idx)
        {
            phase2Triggered[idx] = false;
            wasFalling[idx] = false;
            nextLaserTick[idx] = 0;
        }

        private uint GetDynamicLaserCooldown(float hpRatio)
        {
            // Ubah rentang HP 0.5 -> 0.0 menjadi progress 0.0 -> 1.0
            float progress = MathHelper.Clamp((0.5f - hpRatio) / 0.5f, 0f, 1f);
            return (uint)MathHelper.Lerp(MaxLaserIntervalTicks, MinLaserIntervalTicks, progress);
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

        private void SpawnBouncingSpikes(NPC boss, int count)
        {
            for (int k = 0; k < count; k++)
            {
                float side = (k % 2 == 0) ? -1f : 1f; // Kiri (-1) dan Kanan (+1)

                // Posisi spawn: geser ke sisi kiri/kanan dan agak ke atas (diagonal atas badan)
                float spawnX = boss.Center.X + (side * (boss.width * 0.35f));
                float spawnY = boss.Center.Y - (boss.height * 0.30f);

                // Kecepatan: meluncur diagonal keluar & ke atas
                float speedX = side * (4.5f + (k * 0.9f));
                float speedY = -10.5f - (k % 3) * 1.5f;

                int projIdx = Projectile.NewProjectile(
                    null,
                    spawnX,
                    spawnY,
                    speedX,
                    speedY,
                    ProjectileID.SpikedSlimeSpike,
                    SpikeDamage,
                    1f,
                    Main.myPlayer
                );

                if (projIdx >= 0 && projIdx < Main.maxProjectiles)
                {
                    Main.projectile[projIdx].tileCollide = false;
                    isBouncingSpike[projIdx] = true;
                    bounceLeft[projIdx] = MaxBounces;
                    NetMessage.SendData(27, -1, -1, null, projIdx);
                }
            }
        }

        private void FireRubyLaser(NPC boss, Player target)
        {
            // Posisi rubi di mahkota King Slime (bagian atas tengah)
            Vector2 crownPos = new Vector2(boss.Center.X, boss.Top.Y + 18f);
            Vector2 dir = target.Center - crownPos;
            if (dir.LengthSquared() < 1f) dir = new Vector2(1f, 0f);
            dir.Normalize();

            float speed = 11f;
            int projIdx = Projectile.NewProjectile(
                null,
                crownPos.X,
                crownPos.Y,
                dir.X * speed,
                dir.Y * speed,
                ProjectileID.EyeLaser,
                RubyLaserDamage,
                1f,
                Main.myPlayer
            );

            if (projIdx >= 0 && projIdx < Main.maxProjectiles)
            {
                NetMessage.SendData(27, -1, -1, null, projIdx);
            }
        }

        private void UpdateBouncingSpikes()
        {
            for (int p = 0; p < Main.maxProjectiles; p++)
            {
                if (!isBouncingSpike[p]) continue;

                Projectile proj = Main.projectile[p];
                if (proj == null || !proj.active || proj.type != ProjectileID.SpikedSlimeSpike)
                {
                    isBouncingSpike[p] = false;
                    continue;
                }

                Vector2 nextPos = proj.position + proj.velocity;
                if (Collision.SolidCollision(nextPos, proj.width, proj.height))
                {
                    if (bounceLeft[p] > 0)
                    {
                        bounceLeft[p]--;

                        if (Collision.SolidCollision(new Vector2(nextPos.X, proj.position.Y), proj.width, proj.height))
                            proj.velocity.X = -proj.velocity.X * 0.8f;
                        else
                            proj.velocity.Y = -proj.velocity.Y * 0.8f;

                        proj.netUpdate = true;
                        NetMessage.SendData(27, -1, -1, null, p);
                    }
                    else
                    {
                        isBouncingSpike[p] = false;
                        proj.active = false;
                        NetMessage.SendData(27, -1, -1, null, p);
                    }
                }
            }
        }

        private void OnGameUpdate(EventArgs args)
        {
            UpdateBouncingSpikes();

            for (int i = 0; i < Main.maxNPCs; i++)
            {
                NPC npc = Main.npc[i];
                if (npc == null || !npc.active || npc.type != NPCID.KingSlime)
                {
                    ResetState(i);
                    continue;
                }

                npc.TargetClosest(true);
                if (npc.target < 0 || npc.target >= Main.maxPlayers) continue;
                Player target = Main.player[npc.target];
                if (target == null || !target.active || target.dead) continue;

                float hpRatio = (float)npc.life / Math.Max(1, npc.lifeMax);

                // =========================================================
                // TRANSISI FASE 2: Saat HP <= 50%
                // =========================================================
                if (!phase2Triggered[i] && hpRatio <= 0.5f)
                {
                    phase2Triggered[i] = true;
                    nextLaserTick[i] = Main.GameUpdateCount + 60; // Tembak pertama 1 detik setelah masuk fase 2
                    SendCombatText("RUBY CROWN AWAKENED", Color.Crimson, new Vector2(npc.Center.X, npc.Top.Y - 30f));
                }

                // =========================================================
                // DETEKSI MENDARAT: Keluarkan SpikedSlimeSpike memantul
                // =========================================================
                if (npc.velocity.Y > 1f)
                {
                    wasFalling[i] = true;
                }
                else if (wasFalling[i] && Math.Abs(npc.velocity.Y) <= 0.1f)
                {
                    wasFalling[i] = false;
                    int spikeCount = phase2Triggered[i] ? 6 : 4;
                    SpawnBouncingSpikes(npc, spikeCount);
                }

                // =========================================================
                // FASE 2 (HP <= 50%): Ruby Laser (cooldown 5 detik -> 2 detik)
                // =========================================================
                if (phase2Triggered[i] && Main.GameUpdateCount >= nextLaserTick[i])
                {
                    nextLaserTick[i] = Main.GameUpdateCount + GetDynamicLaserCooldown(hpRatio);
                    FireRubyLaser(npc, target);
                }
            }
        }
    }
}
