namespace SpellBrigadeMonsters.Game;

using System;
using UnityEngine;

/// <summary>
/// The Sporecap's death cloud: the Stinkbug's own (EnemyLocalSpawnOnDeath spawns a StinkbugDamageZone on every peer),
/// but our copy of it, recoloured from the stink's pale blue to a lilac spore haze that suits the mushroom.
/// </summary>
internal static class SporeCloud
{
    public const string Name = "Sporecap_SporeCloud";
    private static readonly Color Spore = new(0.80f, 0.52f, 0.92f);

    public static void Setup(GameObject sporecap, Transform holder)
    {
        var spawn = sporecap.GetComponent<EnemyLocalSpawnOnDeath>();
        var cloud = spawn != null ? spawn.prefabToInstantiateOnDeath : null;
        if (cloud == null)
        {
            ModLog.Warn("Sporecap: its Stinkbug clone spawns nothing on death; it has no spore cloud.");
            return;
        }

        ModLog.Info($"Sporecap: the Stinkbug's death cloud: {MonsterFactory.Describe(cloud.transform)}");
        var copy = UnityEngine.Object.Instantiate(cloud, holder);
        copy.name = Name;
        int systems = 0, mats = 0;
        foreach (var ps in copy.GetComponentsInChildren<ParticleSystem>(true))
        {
            try
            {
                var main = ps.main;
                float a = main.startColor.color.a;
                main.startColor = new ParticleSystem.MinMaxGradient(new Color(Spore.r, Spore.g, Spore.b, a));
                systems++;
            }
            catch (Exception ex)
            {
                ModLog.WarnOnce("spore-ps", $"Sporecap: could not recolour a particle system: {ex.Message}");
            }
        }

        foreach (var r in copy.GetComponentsInChildren<Renderer>(true))
        {
            var shared = r.sharedMaterials;
            for (int i = 0; i < shared.Length; i++)
            {
                var m = shared[i];
                if (m == null) continue;
                var tinted = new Material(m) { name = m.name + " (spores)" };
                foreach (var prop in new[] { "_BaseColor", "_Color", "_TintColor", "_MainColor" })
                {
                    if (!tinted.HasProperty(prop)) continue;
                    var c = tinted.GetColor(prop);
                    float lum = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                    tinted.SetColor(prop, new Color(Spore.r * lum, Spore.g * lum, Spore.b * lum, c.a));
                }

                shared[i] = tinted;
                mats++;
            }

            r.sharedMaterials = shared;
        }

        spawn!.prefabToInstantiateOnDeath = copy;
        ModLog.Info($"Sporecap: spore cloud ready ({systems} particle systems and {mats} materials recoloured).");
    }
}
