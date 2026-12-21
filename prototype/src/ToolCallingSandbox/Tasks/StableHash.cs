using System.Text;

namespace ToolCallingSandbox.Tasks;

public static class StableHash
{
    // fnv-1a 32 bit over utf-8 bytes, stable across runs and machines
    public static uint Fnv1a(string text)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var b in Encoding.UTF8.GetBytes(text))
            {
                hash ^= b;
                hash *= 16777619u;
            }

            return hash;
        }
    }
}
