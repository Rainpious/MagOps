using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace MagOps.Infrastructure.Services;

public static partial class OasisMapJob
{
    // Keep the exact mask used by InspectCoverage, even when the rejected GRD/XYZ is removed.
    // This sidecar is never consulted by the selector and has no role in cache identity.
    private sealed class GridTrialEvidence
    {
        private string? protectionHash;
        private string? sourceHash;

        // Keep missing and unrecognised log fields null. Never substitute requested settings.
        private static object? RangeGridEvidence(string directory)
        {
            string path = Path.Combine(directory, "rangrid.log");
            if (!File.Exists(path)) return null;
            var bytes = File.ReadAllBytes(path);
            var lines = System.Text.Encoding.ASCII.GetString(bytes).Split('\n');
            string? Token(string label)
            {
                var line = lines.LastOrDefault(l => l.TrimStart().StartsWith(label, StringComparison.OrdinalIgnoreCase));
                return line?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            }
            double? ReadNumber(string label) =>
                double.TryParse(Token(label), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
            string? channel = Token("Z column selector");
            return new
            {
                logSha256 = Convert.ToHexString(SHA256.HashData(bytes)),
                channel = channel is { Length: > 2 } && channel[0]=='[' && channel[^1]==']' ? channel[1..^1] : null,
                cellM = ReadNumber("Grid Cell Size"),
                tolerance = ReadNumber("Tolerance Limit in Iteration")
            };
        }

        public void Save(string work,string dir,OasisMapGrid grid,GridTrial trial,
            IReadOnlyList<OasisCoverageCheck> points,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if(protectionHash==null)
            {
                WriteJson(work,"grid-protection.json",points);
                using var list=File.OpenRead(Path.Combine(work,"grid-protection.json"));
                protectionHash=Convert.ToHexString(SHA256.HashData(list));
                using var xyz=File.OpenRead(Path.Combine(dir,"survey.xyz"));
                sourceHash=Convert.ToHexString(SHA256.HashData(xyz));
            }

            var mask=new byte[(grid.Values.Length+7)/8];
            int valid=0;
            for(int i=0;i<grid.Values.Length;i++)
            {
                if((i&65535)==0)token.ThrowIfCancellationRequested();
                if(!float.IsFinite(grid.Values[i]))continue;
                mask[i>>3]|=(byte)(1<<(i&7));
                valid++;
            }
            var reasons=new SortedDictionary<string,int>(StringComparer.Ordinal);
            int filled=0;
            foreach(var point in points)
            {
                if(!grid.HasData(point.X,point.Y))continue;
                reasons[point.Reason]=reasons.GetValueOrDefault(point.Reason)+1;
                filled++;
            }
            string maskHash=Convert.ToHexString(SHA256.HashData(mask));
            string valuesHash=Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(grid.Values.AsSpan())));
            token.ThrowIfCancellationRequested();
            File.WriteAllBytes(Path.Combine(dir,"coverage.bits"),mask);
            WriteJson(dir,"coverage.json",new
            {
                schema=1,grid.Width,grid.Height,grid.X,grid.Y,grid.Cell,
                valid,maskSha256=maskHash,bitOrder="lsb0; index=row*Width+column; row0=Y; 1=finite",
                valuesSha256=valuesHash,valuesFormat=BitConverter.IsLittleEndian?"float32-le":"float32-be",
                surveySha256=sourceHash,protectionSha256=protectionHash,
                protectedCount=points.Count,filled,byReason=reasons,trial,rangeGrid=RangeGridEvidence(dir)
            });
        }
    }
}
