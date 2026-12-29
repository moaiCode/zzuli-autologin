using System.Reflection;

namespace ZzuliApp
{
    internal static class AppInfo
    {
        public static string Version
        {
            get
            {
                try
                {
                    object[] attrs = typeof(AppInfo).Assembly.GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false);
                    if (attrs.Length > 0)
                    {
                        string v = ((AssemblyInformationalVersionAttribute)attrs[0]).InformationalVersion;
                        if (!string.IsNullOrEmpty(v)) return v;
                    }
                }
                catch { }
                return "dev";
            }
        }
    }
}