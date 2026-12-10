namespace NightSight.Core.Platform;

/// <summary>Minimal och tolerant EDID-tolkning. Returnerar null för fält som inte går att läsa.</summary>
public sealed record EdidInfo(
    int? PreferredWidth,
    int? PreferredHeight,
    double? PreferredRefreshHz,
    int? RangeMinHz,
    int? RangeMaxHz,
    double MaxDetailedRefreshAtPreferred,
    bool HasAmdFreeSyncBlock,
    bool HasHdmiVrr)
{
    public static EdidInfo? Parse(byte[]? edid)
    {
        if (edid is null || edid.Length < 128) return null;
        // Header 00 FF FF FF FF FF FF 00
        if (edid[0] != 0x00 || edid[1] != 0xFF || edid[7] != 0x00) return null;
        if (Checksum(edid, 0) != 0) return null;

        int? prefW = null, prefH = null, rangeMin = null, rangeMax = null;
        double? prefHz = null;
        var timings = new List<(int W, int H, double Hz)>();

        for (var i = 0; i < 4; i++)
        {
            var o = 54 + i * 18;
            ParseDescriptor(edid, o, timings, ref rangeMin, ref rangeMax);
        }

        if (timings.Count > 0)
        {
            prefW = timings[0].W;
            prefH = timings[0].H;
            prefHz = timings[0].Hz;
        }

        var amd = false;
        var hdmiVrr = false;
        var extensions = edid[126];
        for (var e = 1; e <= extensions && (e + 1) * 128 <= edid.Length; e++)
        {
            var b = e * 128;
            if (edid[b] != 0x02) continue; // endast CTA-861
            var dtdStart = edid[b + 2];
            // Datablock
            var p = b + 4;
            while (p < b + dtdStart && p < edid.Length)
            {
                var tag = edid[p] >> 5;
                var len = edid[p] & 0x1F;
                if (tag == 3 && len >= 3 && p + 3 < edid.Length)
                {
                    var oui = edid[p + 1] | (edid[p + 2] << 8) | (edid[p + 3] << 16);
                    if (oui == 0x00001A) amd = true; // AMD FreeSync VSDB
                    if (oui == 0xC45DD8 && len >= 9 && p + 9 < edid.Length)
                    {
                        // HDMI Forum VSDB: VRRmin i byte 9 (bitar 0-5)
                        if ((edid[p + 9] & 0x3F) > 0) hdmiVrr = true;
                    }
                }
                p += len + 1;
            }
            if (dtdStart >= 4)
            {
                for (var o = b + dtdStart; o + 18 <= b + 127; o += 18)
                {
                    int? dummyMin = null, dummyMax = null;
                    ParseDescriptor(edid, o, timings, ref dummyMin, ref dummyMax);
                }
            }
        }

        var maxAtPref = prefW is null ? 0 : timings.Where(t => t.W == prefW && t.H == prefH).Select(t => t.Hz).DefaultIfEmpty(0).Max();
        return new EdidInfo(prefW, prefH, prefHz, rangeMin, rangeMax, maxAtPref, amd, hdmiVrr);
    }

    private static void ParseDescriptor(byte[] edid, int o, List<(int, int, double)> timings, ref int? rangeMin, ref int? rangeMax)
    {
        if (o + 18 > edid.Length) return;
        var pixelClock = edid[o] | (edid[o + 1] << 8);
        if (pixelClock != 0)
        {
            var hActive = edid[o + 2] | ((edid[o + 4] & 0xF0) << 4);
            var hBlank = edid[o + 3] | ((edid[o + 4] & 0x0F) << 8);
            var vActive = edid[o + 5] | ((edid[o + 7] & 0xF0) << 4);
            var vBlank = edid[o + 6] | ((edid[o + 7] & 0x0F) << 8);
            var interlaced = (edid[o + 17] & 0x80) != 0;
            var total = (double)(hActive + hBlank) * (vActive + vBlank);
            if (total > 0 && hActive > 0 && vActive > 0 && !interlaced)
            {
                timings.Add((hActive, vActive, pixelClock * 10_000.0 / total));
            }
            return;
        }
        if (edid[o + 3] == 0xFD)
        {
            var flags = edid[o + 4];
            var minV = edid[o + 5] + ((flags & 0x01) != 0 ? 255 : 0);
            var maxV = edid[o + 6] + ((flags & 0x02) != 0 ? 255 : 0);
            if (minV > 0 && maxV >= minV)
            {
                rangeMin = minV;
                rangeMax = maxV;
            }
        }
    }

    private static int Checksum(byte[] data, int offset)
    {
        var sum = 0;
        for (var i = offset; i < offset + 128; i++) sum += data[i];
        return sum & 0xFF;
    }
}
