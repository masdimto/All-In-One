using System;
using Terraria;
using Terraria.ID;
using TerrariaApi.Server;
using TShockAPI;

namespace ReworkLargeGem
{
    [ApiVersion(2, 1)]
    public class LargeGemBuffPlugin : TerrariaPlugin
    {
        public override string Name => "Rework Large Gem";
        public override string Author => "Kamu";
        public override string Description => "Memberikan buff untuk 1 Large Gem paling kiri di inventory.";
        public override Version Version => new Version(1, 0, 0);

        private int _tickCounter = 0;

        public LargeGemBuffPlugin(Main game) : base(game)
        {
        }

        public override void Initialize()
        {
            ServerApi.Hooks.GameUpdate.Register(this, OnGameUpdate);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ServerApi.Hooks.GameUpdate.Deregister(this, OnGameUpdate);
            }
            base.Dispose(disposing);
        }

        private void OnGameUpdate(EventArgs args)
        {
            _tickCounter++;

            // Cek setiap 60 tick (sekitar 1 detik) agar server tetap ringan
            if (_tickCounter % 60 != 0)
                return;

            // Spelunker berkala untuk Large Amber (tiap 5 detik / 300 tick)
            bool triggerSpelunker = (_tickCounter % 300 == 0);

            foreach (TSPlayer player in TShock.Players)
            {
                if (player == null || !player.Active || player.Dead)
                    continue;

                ApplyGemBuffs(player, triggerSpelunker);
            }

            if (_tickCounter >= 3000)
                _tickCounter = 0;
        }

        private void ApplyGemBuffs(TSPlayer player, bool triggerSpelunker)
        {
            // Durasi buff dalam tick (180 tick = 3 detik)
            const int buffDuration = 180;

            // Cek inventory utama dari slot paling kiri (0) sampai 49
            Item[] inv = player.TPlayer.inventory;
            for (int i = 0; i < 50; i++)
            {
                if (inv[i] == null || inv[i].stack <= 0)
                    continue;

                switch (inv[i].type)
                {
                    // 1. Large Amber (Mining)
                    case ItemID.LargeAmber:
                        player.SetBuff(BuffID.Mining, buffDuration);
                        player.SetBuff(BuffID.Shine, buffDuration);
                        if (triggerSpelunker)
                        {
                            player.SetBuff(BuffID.Spelunker, 180);
                        }
                        return;

                    // 2. Large Sapphire (Fishing)
                    case ItemID.LargeSapphire:
                        player.SetBuff(BuffID.Fishing, buffDuration);
                        player.SetBuff(BuffID.Sonar, buffDuration);
                        player.SetBuff(BuffID.Crate, buffDuration);
                        return;

                    // 3. Large Ruby (Combat / Berserk)
                    case ItemID.LargeRuby:
                        player.SetBuff(BuffID.Wrath, buffDuration);
                        player.SetBuff(BuffID.Rage, buffDuration);

                        float hpRatio = (float)player.TPlayer.statLife / player.TPlayer.statLifeMax2;
                        if (hpRatio <= 0.4f)
                        {
                            player.SetBuff(BuffID.Swiftness, buffDuration);
                            player.SetBuff(BuffID.Heartreach, buffDuration);
                        }
                        return;

                    // 4. Large Emerald (Builder / Summoner)
                    case ItemID.LargeEmerald:
                        player.SetBuff(BuffID.Builder, buffDuration);
                        player.SetBuff(BuffID.Calm, buffDuration);
                        player.SetBuff(BuffID.Summoning, buffDuration);
                        return;

                    // 5. Large Amethyst (Magic)
                    case ItemID.LargeAmethyst:
                        player.SetBuff(BuffID.ManaRegeneration, buffDuration);
                        player.SetBuff(BuffID.MagicPower, buffDuration);
                        player.SetBuff(BuffID.Clairvoyance, buffDuration);
                        return;

                    // 6. Large Topaz (Explorer)
                    case ItemID.LargeTopaz:
                        player.SetBuff(BuffID.Swiftness, buffDuration);
                        player.SetBuff(BuffID.NightOwl, buffDuration);
                        player.SetBuff(BuffID.Hunter, buffDuration);
                        player.SetBuff(BuffID.Shine, buffDuration);
                        return;

                    // 7. Large Diamond (Tank / Survival)
                    case ItemID.LargeDiamond:
                        player.SetBuff(BuffID.Ironskin, buffDuration);
                        player.SetBuff(BuffID.Endurance, buffDuration);
                        player.SetBuff(BuffID.Thorns, buffDuration);
                        player.SetBuff(BuffID.ObsidianSkin, buffDuration);
                        return;
                }
            }
        }
    }
}
