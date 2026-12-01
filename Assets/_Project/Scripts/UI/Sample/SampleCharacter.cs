#if UNITY_EDITOR // test data: never part of a build
using System.Collections.Generic;
using Safehouse.Core;

namespace Safehouse.UI.Sample
{
    /// <summary>
    /// The character a brand-new data folder starts with, so the GEAR screen has something to show before any
    /// character has been imported or created: a real profile whose stash, rig, backpack and worn gear are the
    /// sample items (<see cref="SampleStash"/>, <see cref="SampleLoadout"/>). It is saved like any other, so it
    /// can be played with and changed; it is never re-created once the folder has a character.
    /// </summary>
    public static class SampleCharacter
    {
        public const string Name = "Sample Operator";

        /// <summary>
        /// A fresh sample with its own random id: every player's first character must be told apart on a shared
        /// server (folders made before this all had 5a3b1e0c…, which the server still copes with).
        /// </summary>
        public static Profile Build(IReadOnlyDictionary<string, ItemDefinition> catalog) =>
            Profile.CreateNew(System.Guid.NewGuid().ToString("N"), Name).With(
                stash: SampleStash.Build(catalog, Profile.DefaultStashWidth, Profile.DefaultStashHeight),
                rig: SampleLoadout.BuildRig(catalog),
                backpack: SampleLoadout.BuildBackpack(catalog),
                loadout: SampleLoadout.BuildEquipped(catalog));
    }
}
#endif
