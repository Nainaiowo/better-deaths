# GCD HUD: one-minute damage effects

Cyan means a PvE effect **you applied** from a 60-second cooldown that increases damage, raises a listed attack's potency, or guarantees a critical/direct hit. Two 55-second attack enhancers also qualify: Reassemble and Acceleration. A one-minute attack, resource generator, combo unlock, or shortened cast is not enough on its own. This is an audit of damage buffs, not a list of every job's odd-minute rotation. Level-synced actions count. PvP, roleplay actions, and duty-specific kits are out of scope.

Checked the [official job guides](https://na.finalfantasyxiv.com/jobguide/battle/) and the game data for [actions](https://github.com/xivapi/ffxiv-datamining/blob/master/csv/en/Action.csv), [action descriptions](https://github.com/xivapi/ffxiv-datamining/blob/master/csv/en/ActionTransient.csv), and [statuses](https://github.com/xivapi/ffxiv-datamining/blob/master/csv/en/Status.csv).

| Job | Result |
| --- | --- |
| Paladin | Fight or Flight; Requiescat (also granted by Imperator) for Holy Spirit, Holy Circle, Confiteor and its three combo GCDs. Blade of Honor is a separate follow-up. |
| Warrior | Berserk: damaging weaponskills. Inner Release: Fell Cleave and Decimate only. Inner Strength and Primal Rend Ready do not extend the window. |
| Dark Knight | No qualifying damage modifier. Blood Weapon grants resources; Delirium changes the available attacks or their cost. |
| Gunbreaker | No Mercy. Ready to Break and Ready to Reign do not prolong it. |
| White Mage | No qualifying effect. Thin Air changes MP cost; Presence of Mind is not a one-minute buff. |
| Scholar | No qualifying effect. Recitation guarantees a healing crit, not a damage crit. |
| Astrologian | No general self-damage multiplier on exactly 60s. Earthly Star has a stronger delayed detonation (see below). The Balance / The Spear come from alternating 55s draws and can be played on self or another player. |
| Sage | No qualifying effect. Psyche is a hit, not a buff. |
| Monk | Riddle of Fire, not the follow-up action's ready status. |
| Dragoon | Lance Charge and Geirskogul's active gauge window: Blood of the Dragon at effective levels 60-69, Life of the Dragon with the level-70 upgrade. Nastrond Ready is not a substitute for either window. |
| Ninja | Kassatsu: damaging ninjutsu, including Doton placement. Trick Attack / Kunai's Bane: only damage to a target bearing this Ninja's mark. Dokumori remains gold. |
| Samurai | No qualifying effect. Senei/Guren are hits; Meikyo Shisui enables combos and is on a 55-second recharge. |
| Reaper | No qualifying effect. Gluttony grants access to Executioner attacks; it is not a general damage multiplier. |
| Viper | No qualifying effect. Reawaken is a gauge phase, not a one-minute damage modifier. |
| Bard | No qualifying effect. Sidewinder deals damage directly. |
| Machinist | Reassemble (55s): an eligible direct weaponskill hit recorded as both critical and direct. Full Metal Field explicitly does not benefit. Bioblaster's initial hit can benefit; its DoT ticks do not. |
| Dancer | Flourish grants ready effects. At level 96 its Finishing Move follow-up also grants the ordinary Standard Finish damage buff; that same buff can be refreshed with Standard Step. Do not label continuous Standard Finish uptime as one long Flourish window. |
| Black Mage | No qualifying effect. Triplecast changes cast time; Ley Lines is on a two-minute recharge. |
| Summoner | Aethercharge (also Arcanist), for Ruin, Ruin II, Ruin III and Outburst. Require a confirmed Aethercharge and an active summon timer. Later demi phases replace spells and are not treated as the potency buff. |
| Red Mage | Acceleration (55s): Scatter and its upgrade Impact have an explicit potency bonus. Verthunder/Veraero's shorter cast and the separate Grand Impact Ready effect are not that bonus. |
| Pictomancer | No qualifying effect. Hammer Time grants access to a combo whose attacks have their own guaranteed hits. |
| Blue Mage | Your Off-guard on eligible damage; your Peculiar Light for eligible magic damage. Confirmed Mortal Flame and Breath of Magic applications count on the marked recipient. Fixed damage, fractional HP, HP-setting and instant-kill spells do not. Moon Flute is not a one-minute cooldown. |
| Beastmaster | No verified qualifying modifier in the base job's 60-second actions. Shield Charge is a hit; Scouring Ash is a cleanse/resource effect. No assumed windows for familiar AI or Crucible items. |

Timeline measures observed uptime; overlapping personal buffs share one cyan lane. History checks the confirmed local action, its actual targets, and their hit types before the game's effect handler applies new effects. A missed observation is not replaced with a guessed buff. The two-minute gold markers and clipping rules are independent.

## Second pass: findings before release

Compared the 21 standard jobs' official PvE action tables, including 55s candidates, with the action, status, job-category and trait rows in [this pinned game-data export](https://github.com/xivapi/ffxiv-datamining/tree/a9f3a282a0e6070fdc0469b6d4e3e7ea17e16edf/csv/en). Used the sheets for the two limited jobs, whose guides do not have equivalent action tables. Cross-checked the plugin's Party Cooldowns one-minute selections, which include attacks/resources as well as buffs and therefore are not a list to copy wholesale. This was a source and compiled-rule audit, not 23 in-game playtests.

### Original findings (addressed in the local build)

1. **Dragoon, level 60 until the level-70 trait:** the [official gauge description](https://na.finalfantasyxiv.com/jobguide/dragoon/) explicitly says Blood of the Dragon increases damage. The HUD only accepts [Dalamud's Life-of-the-Dragon state](https://github.com/goatcorp/Dalamud/blob/master/Dalamud/Game/ClientState/JobGauge/Types/DRGGauge.cs), and its only gauge label is Life. Track the earlier active state separately; verify a synced Geirskogul with and without Lance Charge so the overlapping buff cannot mask a missing indicator.
2. **Blue Mage, damage-over-time applications:** the History capture skips targets with no direct damage entry and only makes a special exception for Ninja's Doton. Mortal Flame and Breath of Magic deal damage over time without an upfront hit. The compiled coverage rule rejects Off-guard + Mortal Flame (1717/34579) and Peculiar Light + Breath of Magic (1721/34567) when there is no direct hit. Use evidence that the local spell applied its damaging status on the marked enemy, not merely its cast or a later tick. A resisted or failed application must remain unmarked. [Original spell descriptions](https://github.com/xivapi/ffxiv-datamining/blob/a9f3a282a0e6070fdc0469b6d4e3e7ea17e16edf/csv/en/ActionTransient.csv)
3. **Blue Mage, fixed damage:** for a direct physical hit, the compiled rule returns true for Off-guard + 1000 Needles (1717/11397). The spell explicitly deals a fixed amount, so the icon must not claim it gained damage. Also verify percentage-HP and special-result spells rather than treating every damage entry as buffable.

Regression coverage now exercises both Dragoon windows, applications and rejection cases for each Blue Mage DoT, and fixed/HP-based actions. These are automated packet-field and policy tests, not live playtests.

### Decisions at audit time

- **55-second personal effects:** Reassemble and Acceleration are included; see the table above. SAM Meikyo Shisui remains separate: unlocking a combo bonus or Tendo is not a multiplier on every weaponskill. [Machinist](https://na.finalfantasyxiv.com/jobguide/machinist/) / [Red Mage](https://na.finalfantasyxiv.com/jobguide/redmage/) / [Samurai](https://na.finalfantasyxiv.com/jobguide/samurai/)
- **AST cards:** Balance and Spear are real targeted damage buffs, not buffs on the AST just because they drew a card. A self-play is a possible personal case under a broader 55s policy; showing cards *received from others* would be a different feature. **Earthly Star** is a separate exact-60s edge: Giant Dominance changes the damage of the detonation, not Malefic or every spell cast while the star is on the ground. Only include it if delayed/empowered follow-ups are intended. [Astrologian](https://na.finalfantasyxiv.com/jobguide/astrologian/)
- **One-minute burst actions versus buffed damage:** DRK Delirium, DNC Flourish, RPR Gluttony, PCT Hammer Time, WAR Infuriate, GNB Bloodfest, and SMN demi phases matter to a rotation. They grant resources or access to particular attacks. Showing those individual enabled attacks as such could be useful, but treating all attacks during those effects as buffed would be wrong. Dancer's [Finishing Move](https://na.finalfantasyxiv.com/jobguide/dancer/) is the follow-up/maintenance overlap described above.
- **Level sync and duration checks:** SMN Aethercharge starts at 6 and upgrades to Dreadwyrm Trance with the level-58 trait. SCH Recitation and SGE Soteria can reach 60s through traits, but are healing tools. SAM's trait reduces Guren/Senei to 60s; they are direct hits. A 60s *duration* is not enough: for example, Dancer's Standard Finish can be maintained through a 30s step.
- **Base classes:** GLA has Fight or Flight, MRD has Berserk, LNC has Lance Charge, ROG has Trick Attack, ACN has Aethercharge. PGL, ARC, CNJ and THM had no additional qualifying native effect. These were checked independently of the upgraded jobs.
- **Limited-job boundary:** BLU's job-specific 60s sheet rows are Off-guard, Peculiar Light, Mountain Buster, Shock Strike, Devour, Quasar and J Kick; only the first two are enemy damage-amplifying windows. BST's job-specific player rows at 60s are Shield Charge and Scouring Ash. This does not establish that every familiar's independent actions have been observed in-game.
