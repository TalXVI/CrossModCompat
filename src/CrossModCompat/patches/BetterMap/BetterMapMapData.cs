using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace CrossModCompat
{
    // Iron Gate's Minimap save blob leaves zero room for mod metadata, and BetterMap writes volatile load-order-bound
    // PinType integer slot IDs straight into the map bytes so every slot shuffle scrambles every saved pin on your
    // map. So we have to bolt a binary category trailer onto the ass end of the compressed map payload where vanilla
    // and non-CMC readers stop looking.
    internal sealed class BetterMapMapData
    {
        // "DNMP" is left over from DeepNorthCompat, keep it so old map saves keep their pin categories
        private const int Magic = 0x444E4D50;
        private const int MetadataVersion = 2;

        internal sealed class Identity
        {
            internal int Category;
            internal bool Automatic;
            internal bool Legacy;

            internal Identity(int category, bool automatic, bool legacy = false)
            {
                Category = category;
                Automatic = automatic;
                Legacy = legacy;
            }

            internal bool Valid =>
                Category == -1 ? !Automatic : BetterMapAccess.SerializableCategory(Category) && !Legacy;
        }

        internal sealed class Row
        {
            internal string Name = "";
            internal Vector3 Position;
            internal int Type;
            internal int TypeOffset;
            internal long Owner;
            internal bool Checked;
            internal string Author = "";
            internal Identity Identity = new Identity(-1, false);

            // Pass pre-formatted author string in so we don't allocate in the loop, check cheap fields first
            internal bool Matches(Minimap.PinData pin, string author, int slots)
            {
                bool typeMatch =
                    (int)pin.m_type == Type || ((Type < 0 || Type >= slots) && pin.m_type == Minimap.PinType.Icon3);

                bool identityMatch = pin.m_ownerID == Owner && pin.m_checked == Checked;
                return pin.m_pos == Position && typeMatch && identityMatch && pin.m_name == Name && author == Author;
            }
        }

        internal readonly List<Row> Rows = [];
        private readonly byte[] input;
        private readonly byte[] body;
        private readonly int version;
        private readonly int nativeLength;
        private readonly int tailStart;
        private readonly bool shared;
        internal bool HasMetadata { get; private set; }

        internal BetterMapMapData(byte[] input, bool shared, bool ignoreMetadata = false)
        {
            this.input = input;
            this.shared = shared;
            nativeLength = input.Length;
            Identity[]? identities = ignoreMetadata ? null : ReadMetadata(input, out nativeLength);
            HasMetadata = identities != null;
            var outer = new ZPackage(input);
            version = outer.ReadInt();
            if (version < 1 || version > (shared ? 3 : 8))
                throw new NotSupportedException("Unsupported native map version " + version);

            ZPackage package;
            if (shared || version >= 7)
                package = shared ? outer : outer.ReadCompressedPackage();
            else
                package = new ZPackage(outer.ReadByteArray(nativeLength - 4));

            body = shared ? input : package.GetArray();
            tailStart = outer.GetPos();
            ReadBody(package);

            if (identities != null)
                MergeIdentities(identities);
        }

        private void ReadBody(ZPackage package)
        {
            int limit = shared ? nativeLength : package.Size();
            int size = package.ReadInt();
            // Use long so a bogus size can't overflow past the limit check
            long cells = shared ? size : (long)size * size;
            long next = package.GetPos() + cells * (!shared && version >= 5 ? 2 : 1);
            if (size < 0 || next > limit)
                throw new InvalidDataException("Map exploration length exceeds its body.");

            package.SetPos((int)next);

            if (version >= 2)
                ReadRows(package, limit);
        }

        private void ReadRows(ZPackage package, int limit)
        {
            int count = package.ReadInt();
            if (count < 0 || count > (limit - package.GetPos()) / 17)
                throw new InvalidDataException("Invalid native pin count.");

            for (int i = 0; i < count; i++)
                Rows.Add(ReadRow(package));
        }

        private Row ReadRow(ZPackage package)
        {
            var row = new Row();

            if (shared)
                row.Owner = package.ReadLong();

            row.Name = package.ReadString();
            row.Position = package.ReadVector3();
            row.TypeOffset = package.GetPos();
            row.Type = package.ReadInt();

            if (shared || version >= 3)
                row.Checked = package.ReadBool();

            if (!shared && version >= 6)
                row.Owner = package.ReadLong();

            if ((shared && version >= 3) || (!shared && version >= 8))
                row.Author = package.ReadString();

            return row;
        }

        private void MergeIdentities(Identity[] identities)
        {
            if (identities.Length != Rows.Count)
            {
                throw new InvalidDataException("BetterMap metadata pin count disagrees with the native body.");
            }

            for (int i = 0; i < Rows.Count; i++)
                Rows[i].Identity = identities[i];
        }

        // Don't bother copying/recompressing the whole map if nothing needed remapping
        internal byte[] Translate(Func<int, Minimap.PinType?> typeFor)
        {
            // Maps this old aren't compressed and can't have BetterMap pins, so Rewrap doesn't know how to write them
            if (!shared && version < 7)
                return input;

            byte[]? changed = null;
            foreach (Row row in Rows)
            {
                if (row.Identity.Category < 0)
                    continue;

                Minimap.PinType? allocated = typeFor(row.Identity.Category);
                if (!allocated.HasValue)
                    continue;

                int type = (int)allocated.Value;
                if (type == row.Type)
                    continue;

                changed ??= Slice(body, 0, shared ? nativeLength : body.Length);
                Array.Copy(BitConverter.GetBytes(type), 0, changed, row.TypeOffset, 4);
                row.Type = type;
            }

            return changed == null ? input : Rewrap(changed);
        }

        private byte[] Rewrap(byte[] payload)
        {
            if (shared)
                return payload;

            var wrapper = new ZPackage();
            wrapper.Write(version);
            wrapper.WriteCompressed(new ZPackage(payload));
            return Join(wrapper.GetArray(), Slice(input, tailStart, nativeLength - tailStart));
        }

        internal static byte[] Append(byte[] native, Identity[] identities)
        {
            var trailer = new ZPackage();
            trailer.Write(MetadataVersion);
            trailer.Write(identities.Length);

            foreach (Identity identity in identities)
            {
                if (!identity.Valid)
                    throw new InvalidDataException("Invalid category metadata.");

                trailer.Write(identity.Category);
                trailer.Write(identity.Automatic);
                trailer.Write(identity.Legacy);
            }

            byte[] bytes = trailer.GetArray();
            var footer = new ZPackage();
            footer.Write(bytes.Length);
            footer.Write(Magic);
            return Join(native, bytes, footer.GetArray());
        }

        private static Identity[]? ReadMetadata(byte[] input, out int nativeLength)
        {
            nativeLength = input.Length;

            if (input.Length < 8 || BitConverter.ToInt32(input, input.Length - 4) != Magic)
                return null;

            int length = BitConverter.ToInt32(input, input.Length - 8);
            if (length < 8 || length > input.Length - 12)
                throw new InvalidDataException("Invalid BetterMap metadata length.");

            var package = new ZPackage(Slice(input, input.Length - 8 - length, length));
            if (package.ReadInt() != MetadataVersion)
                throw new NotSupportedException("Unsupported BetterMap pin metadata version.");

            int count = package.ReadInt();
            if (count < 0 || 8L + 6L * count != length)
                throw new InvalidDataException("Invalid BetterMap metadata count.");

            var identities = new Identity[count];
            for (int i = 0; i < count; i++)
                identities[i] = ReadIdentity(package);

            nativeLength = input.Length - 8 - length;
            return identities;
        }

        private static Identity ReadIdentity(ZPackage package)
        {
            var identity = new Identity(package.ReadInt(), package.ReadBool(), package.ReadBool());
            if (!identity.Valid)
                throw new InvalidDataException("Invalid BetterMap category metadata.");

            return identity;
        }

        private static byte[] Slice(byte[] source, int start, int length)
        {
            byte[] result = new byte[length];
            Buffer.BlockCopy(source, start, result, 0, length);
            return result;
        }

        private static byte[] Join(params byte[][] parts)
        {
            byte[] result = new byte[parts.Sum(p => p.Length)];
            int offset = 0;
            foreach (byte[] part in parts)
            {
                Array.Copy(part, 0, result, offset, part.Length);
                offset += part.Length;
            }

            return result;
        }
    }
}
