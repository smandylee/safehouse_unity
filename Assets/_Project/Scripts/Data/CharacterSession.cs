using System;
using System.Collections.Generic;
using System.Linq;
using Safehouse.Core;

namespace Safehouse.Data
{
    /// <summary>
    /// The character the player has open, and the one way it changes: build the new version, <see cref="Commit"/>
    /// it (which saves it), and only then does it become the current one. A save that fails throws and leaves
    /// <see cref="Profile"/> as it was, so the screen and the file cannot disagree - the same guarantee the
    /// Python InventorySession gives. Also holds the data-folder lock for as long as the game has it open.
    /// The shared account (hideout + character order) is loaded alongside the character.
    /// </summary>
    public sealed class CharacterSession : IDisposable
    {
        private DataDirectoryLock _lock;

        private CharacterSession(ProfileRepository repository, AccountRepository accountRepository, Account account,
            Profile profile, DataDirectoryLock folderLock)
        {
            Repository = repository;
            AccountRepository = accountRepository;
            Account = account;
            Profile = profile;
            _lock = folderLock;
        }

        /// <summary>Null for an <see cref="Unsaved"/> session.</summary>
        public ProfileRepository Repository { get; }

        /// <summary>Null for an <see cref="Unsaved"/> session.</summary>
        public AccountRepository AccountRepository { get; }

        public Account Account { get; private set; }
        public Profile Profile { get; private set; }

        /// <summary>
        /// True on an account that has no characters yet: <see cref="Profile"/> is a stand-in that is never saved and
        /// cannot be changed, until <see cref="CreateCharacter"/> makes someone.
        /// </summary>
        public bool Pending { get; private set; }

        /// <summary>False when nothing is being written: the changes exist only until the game closes.</summary>
        public bool Saves => Repository != null;

        /// <summary>
        /// Opens the data folder (locking it against a second copy of the game), the account, and a character:
        /// the one with <paramref name="preferredId"/> if it exists, otherwise the first by name. A folder with
        /// no account gets a default one; a folder with no characters gets <paramref name="firstCharacter"/>, saved.
        /// Problems with individual files, and any restore from a backup, are added to <paramref name="notices"/>;
        /// throws <see cref="StorageException"/> if the folder is in use or the first character cannot be saved.
        /// </summary>
        public static CharacterSession Open(IReadOnlyDictionary<string, ItemDefinition> catalog, string folder,
            Func<Profile> firstCharacter, string preferredId, ICollection<string> notices,
            Func<double> clock = null)
        {
            clock = clock ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var folderLock = DataDirectoryLock.Acquire(folder);
            try
            {
                var accountRepository = new AccountRepository(folder);
                var account = accountRepository.Exists
                    ? accountRepository.Load(notices)
                    : accountRepository.CreateDefault();

                var now = clock();
                // Fuel burns only while the game is open (see Tick), so the clock starts again here.
                account = account.With(lastFuelTick: now);
                accountRepository.Save(account);

                var repository = new ProfileRepository(folder, catalog);
                var (profiles, problems) = repository.List(notices);
                foreach (var problem in problems)
                {
                    notices?.Add(problem);
                }

                var chosen = profiles.FirstOrDefault(profile => profile.ProfileId == preferredId) ?? profiles.FirstOrDefault();
                var pending = chosen == null && firstCharacter == null;
                if (pending)
                {
                    chosen = Profile.CreateNew(Guid.NewGuid().ToString("N"), "Nobody");
                }
                else if (chosen == null)
                {
                    chosen = firstCharacter();
                    chosen = HideoutRules.EnsureRoomStashSize(HideoutLoader.Load(), chosen);
                    repository.Save(chosen);

                    if (!account.CharacterOrder.Contains(chosen.ProfileId))
                    {
                        account = account.With(characterOrder: account.CharacterOrder.Concat(new[] { chosen.ProfileId }));
                        accountRepository.Save(account);
                    }
                }
                else
                {
                    var resized = HideoutRules.EnsureRoomStashSize(HideoutLoader.Load(), chosen);
                    if (resized != chosen)
                    {
                        repository.Save(resized);
                        chosen = resized;
                    }
                }

                var session = new CharacterSession(repository, accountRepository, account, chosen, folderLock) { Pending = pending };
                session.Tick(now);
                return session;
            }
            catch
            {
                folderLock.Dispose();
                throw;
            }
        }

        /// <summary>The longest stretch one tick burns fuel for: a computer that slept was not playing.</summary>
        private const double MaxFuelSeconds = 300.0;

        /// <summary>
        /// Moves the hideout on to <paramref name="now"/>: the generator burns fuel, and every character at home rests
        /// for the time since they last did (the game being closed included). True when a character changed.
        /// </summary>
        public bool Tick(double now)
        {
            var definition = HideoutLoader.Load();
            var perks = new HideoutPerks(definition, Account);
            var rested = Account.Rested.ToDictionary(pair => pair.Key, pair => pair.Value);
            var changed = false;
            foreach (var profile in Characters())
            {
                var home = HideoutPerks.IsHome(profile) && !OnATrip(profile);
                if (!home || !rested.TryGetValue(profile.ProfileId, out var since) || since > now)
                {
                    rested[profile.ProfileId] = now;
                    continue;
                }

                var result = perks.Rest(profile, (now - since) / 3600.0);
                rested[profile.ProfileId] = Math.Min(now, since + result.Used * 3600.0);
                if (result.Profile == profile)
                {
                    continue;
                }

                changed = true;
                if (profile.ProfileId == Profile.ProfileId)
                {
                    Commit(result.Profile);
                }
                else
                {
                    Repository.Save(result.Profile);
                }
            }

            var seconds = Account.LastFuelTick == 0.0 ? 0.0 : Math.Min(MaxFuelSeconds, now - Account.LastFuelTick);
            Commit(Account.With(
                hideout: HideoutRules.TickFuel(definition, Account.Hideout, Account.Population, seconds / 3600.0),
                lastFuelTick: now, rested: rested));
            return changed;
        }

        /// <summary>A member who went down is still out there until the trip is over.</summary>
        public bool OnATrip(Profile profile)
        {
            if (Repository == null || profile.Status != CharacterSheet.Downed)
            {
                return false;
            }

            try
            {
                return new ExpeditionRepository(AccountRepository.DataFolder).FindFor(profile.ProfileId) != null;
            }
            catch (StorageException)
            {
                return true;
            }
        }

        /// <summary>A session that never touches the disk, for when the real one cannot be opened.</summary>
        public static CharacterSession Unsaved(Profile profile, Account account = null) =>
            new CharacterSession(null, null, account ?? Account.CreateNew(), profile, null);

        /// <summary>Saves the candidate and makes it the current profile. Throws, changing nothing, if it cannot be saved.</summary>
        public void Commit(Profile candidate)
        {
            if (Pending)
            {
                throw new StorageException("Create a character first.");
            }

            if (candidate.ProfileId != Profile.ProfileId)
            {
                throw new StorageException("A change can only be committed to the character that is open.");
            }

            Repository?.Save(candidate);
            Profile = candidate;
        }

        /// <summary>Saves the candidate and makes it the current account. Throws, changing nothing, if it cannot be saved.</summary>
        public void Commit(Account candidate)
        {
            AccountRepository?.Save(candidate);
            Account = candidate;
        }

        /// <summary>Reads the open character and the account back from disk after another writer, such as an expedition, changed them.</summary>
        public void Reload(ICollection<string> notices = null)
        {
            if (Repository == null || Pending)
            {
                return;
            }

            Profile = Repository.Load(Profile.ProfileId, notices);
            if (AccountRepository != null)
            {
                Account = AccountRepository.Load(notices);
            }
        }

        /// <summary>
        /// Saves a new character with the given Gundog sheet, adds them to the account, and opens them.
        /// The current character is left as it was if the save fails.
        /// </summary>
        public Profile CreateCharacter(string displayName, IReadOnlyDictionary<string, string> bio, GundogSheet sheet,
            Func<Profile, Profile> firstKit = null)
        {
            if (Repository == null)
            {
                throw new StorageException("A character cannot be created while saving is unavailable.");
            }

            if (Repository.CharacterIds().Count >= CharacterSheet.MaxCharacters)
            {
                throw new StorageException($"At most {CharacterSheet.MaxCharacters} characters can be kept.");
            }

            var profile = HideoutRules.EnsureRoomStashSize(HideoutLoader.Load(),
                Profile.CreateNew(Guid.NewGuid().ToString("N"), displayName, bio: bio, gundog: sheet));
            if (Pending && firstKit != null)
            {
                profile = firstKit(profile);
            }

            Repository.Save(profile);
            if (!Account.CharacterOrder.Contains(profile.ProfileId))
            {
                var account = Account.With(characterOrder: Account.CharacterOrder.Concat(new[] { profile.ProfileId }));
                AccountRepository.Save(account);
                Account = account;
            }

            Profile = profile;
            Pending = false;
            return profile;
        }

        /// <summary>
        /// Rewrites the open character's name, bio and Gundog sheet, keeping everything else (stash, money, health,
        /// quests). Not while they are out on an expedition, whose fights read the sheet they left with.
        /// Throws, changing nothing, if the character is away or the save fails.
        /// </summary>
        public Profile EditCharacter(string displayName, IReadOnlyDictionary<string, string> bio, GundogSheet sheet)
        {
            if (Profile.Status == CharacterSheet.OnExpedition)
            {
                throw new StorageException("A character's sheet cannot be changed while they are on an expedition.");
            }

            if (Profile.Status == CharacterSheet.AtTable)
            {
                throw new StorageException("A character's sheet cannot be changed while they are at a GM table.");
            }

            Commit(Profile.With(displayName: displayName, bio: bio, gundog: sheet ?? GundogSheet.Blank));
            return Profile;
        }

        /// <summary>Opens another character. The current one is untouched if that fails.</summary>
        public void Switch(string profileId, ICollection<string> notices = null)
        {
            if (Repository == null)
            {
                throw new StorageException("Characters cannot be switched while saving is unavailable.");
            }

            Profile = Repository.Load(profileId, notices);
            Pending = false;
        }

        /// <summary>The characters that can be opened, by name.</summary>
        public IReadOnlyList<Profile> Characters(ICollection<string> notices = null) =>
            Repository == null ? new[] { Profile } : Repository.List(notices).Profiles;

        public void Dispose()
        {
            _lock?.Dispose();
            _lock = null;
        }
    }
}
