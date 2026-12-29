using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace ZzuliApp
{
    // Version numbers are plain stable semantic versions x.y.z in VERSION, tags (vX.Y.Z),
    // installer names, and assembly version stamps. Prerelease/build metadata is not accepted
    // by the automatic updater.
    internal static class VersionUtil
    {
        private const string Pattern = @"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$";

        public static bool TryParseStable(string raw, out int major, out int minor, out int patch)
        {
            major = minor = patch = 0;
            if (string.IsNullOrEmpty(raw)) return false;
            string s = raw.Trim();
            Match m = Regex.Match(s, Pattern, RegexOptions.CultureInvariant);
            if (!m.Success) return false;
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out major)) return false;
            if (!int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out minor)) return false;
            if (!int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out patch)) return false;
            return true;
        }

        public static bool TryNormalizeStable(string raw, out string normalized)
        {
            normalized = "";
            int a, b, c;
            if (!TryParseStable(raw, out a, out b, out c)) return false;
            normalized = a.ToString(CultureInfo.InvariantCulture) + "." + b.ToString(CultureInfo.InvariantCulture) + "." + c.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        public static bool TryParseReleaseTag(string tag, out string normalized)
        {
            normalized = "";
            if (string.IsNullOrEmpty(tag) || !tag.StartsWith("v", StringComparison.Ordinal)) return false;
            return TryNormalizeStable(tag.Substring(1), out normalized);
        }

        public static int CompareStable(string left, string right)
        {
            int la, lb, lc, ra, rb, rc;
            if (!TryParseStable(left, out la, out lb, out lc) || !TryParseStable(right, out ra, out rb, out rc))
                throw new FormatException("Invalid stable version");
            if (la != ra) return la < ra ? -1 : 1;
            if (lb != rb) return lb < rb ? -1 : 1;
            if (lc != rc) return lc < rc ? -1 : 1;
            return 0;
        }

        public static bool IsNewer(string candidate, string current)
        {
            return CompareStable(candidate, current) > 0;
        }

        // Installer and EXE version stamps look like "2.4.0" or "2.4.0.0".
        public static bool StampMatches(string stamp, string version)
        {
            string normalized;
            if (!TryNormalizeStable(version, out normalized) || string.IsNullOrEmpty(stamp)) return false;
            string s = stamp.Trim();
            Match m = Regex.Match(s, @"^(\d+)\.(\d+)\.(\d+)(?:\.0)?$", RegexOptions.CultureInvariant);
            if (!m.Success) return false;
            string found = m.Groups[1].Value + "." + m.Groups[2].Value + "." + m.Groups[3].Value;
            string foundNorm;
            if (!TryNormalizeStable(found, out foundNorm)) return false;
            return string.Equals(foundNorm, normalized, StringComparison.Ordinal);
        }
    }

    internal enum UpdateErrorKind
    {
        Unknown,
        Network,
        Timeout,
        RateLimited,
        NotFound,
        InvalidData,
        HashMismatch,
        DiskSpace,
        Permission,
        InstallerInvalid
    }

    internal sealed class UpdateException : Exception
    {
        public UpdateErrorKind Kind { get; private set; }

        public UpdateException(UpdateErrorKind kind, string message)
            : base(message)
        {
            Kind = kind;
        }

        public UpdateException(UpdateErrorKind kind, string message, Exception inner)
            : base(message, inner)
        {
            Kind = kind;
        }
    }

    internal sealed class UpdateInfo
    {
        public string Version;
        public string Tag;
    }
}
