using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.Serialization;

namespace PowerPane.Models
{
    /// <summary>One saved copy of the settings, groups and pins (#402), as its snapshot.json holds it.
    /// SnapshotStore writes and reads it; decision record 0004 explains the layout.</summary>
    [DataContract]
    public sealed class SnapshotInfo
    {
        /// <summary>The format this version writes. A higher number was written by a later version,
        /// which may hold something this one would drop, so it is listed and not restored.</summary>
        public const int CurrentFormat = 1;

        public const string Manual = "manual";
        public const string BeforeRestore = "before-restore";
        public const string BeforeImport = "before-import";
        public const string BeforeUpdate = "before-update";

        [DataMember(Name = "format", Order = 0)]
        public int Format { get; set; }

        /// <summary>The name the person gave it, or null.</summary>
        [DataMember(Name = "name", Order = 1, EmitDefaultValue = false)]
        public string Name { get; set; }

        [DataMember(Name = "reason", Order = 2)]
        public string Reason { get; set; }

        /// <summary>UTC, in the round-trip format, so it sorts and reads the same in every culture.</summary>
        [DataMember(Name = "createdUtc", Order = 3)]
        public string CreatedUtcText { get; set; }

        /// <summary>The version that took it. For a first-start snapshot, the version about to run.</summary>
        [DataMember(Name = "appVersion", Order = 4, EmitDefaultValue = false)]
        public string AppVersion { get; set; }

        [DataMember(Name = "profiles", Order = 5)]
        public List<SnapshotProfile> Profiles { get; set; }

        /// <summary>The snapshot's own folder. Not stored: it is wherever the file was read.</summary>
        public string Folder { get; set; }

        public DateTime CreatedUtc
        {
            get
            {
                DateTime t;
                return DateTime.TryParse(CreatedUtcText, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces, out t) ? t.ToUniversalTime() : DateTime.MinValue;
            }
        }

        /// <summary>Anything but a snapshot that a person took. Only these are ever removed by PowerPane.</summary>
        public bool IsAutomatic { get { return !string.Equals(Reason, Manual, StringComparison.Ordinal); } }

        public bool CanRestore { get { return Format >= 1 && Format <= CurrentFormat; } }
    }

    /// <summary>One profile in a snapshot, and where its groups are.</summary>
    [DataContract]
    public sealed class SnapshotProfile
    {
        [DataMember(Name = "name", Order = 0)]
        public string Name { get; set; }

        /// <summary>The groups folder as the settings store it, with environment names unexpanded.</summary>
        [DataMember(Name = "groupsPath", Order = 1)]
        public string GroupsPath { get; set; }

        /// <summary>The folder inside the snapshot that holds this profile's groups, or null when they
        /// were not saved. Two profiles with one groups folder name the same one.</summary>
        [DataMember(Name = "folder", Order = 2, EmitDefaultValue = false)]
        public string Folder { get; set; }

        /// <summary>The groups folder was there but could not be read, or did not answer. A folder that
        /// simply did not exist has no Folder and is not marked.</summary>
        [DataMember(Name = "unreadable", Order = 3, EmitDefaultValue = false)]
        public bool Unreadable { get; set; }

        /// <summary>Not one of the settings' profiles: a groups folder that no profile used any more,
        /// kept because the restore that this snapshot protects was about to replace it.</summary>
        [DataMember(Name = "extra", Order = 4, EmitDefaultValue = false)]
        public bool Extra { get; set; }

        [DataMember(Name = "groups", Order = 5)]
        public int Groups { get; set; }

        [DataMember(Name = "pins", Order = 6)]
        public int Pins { get; set; }
    }
}
