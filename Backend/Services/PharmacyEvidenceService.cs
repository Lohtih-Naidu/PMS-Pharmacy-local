using System.Buffers.Binary;
using System.Security.Cryptography;
using AuthDemo.Data;
using AuthDemo.Models;

namespace AuthDemo.Services;

public sealed class PharmacyEvidenceService
{
    public const long MaxImageBytes = 10 * 1024 * 1024;
    public const int MaxDimensionPx = 12000;
    public const long MaxPixelCount = 48_000_000;

    private readonly AppDbContext _db;
    public PharmacyEvidenceService(AppDbContext db) => _db = db;

    public sealed record ValidatedImage(string ContentType, byte[] CleanBytes, string Sha256, int Width, int Height, string SafeFileName);

    public sealed record ImageValidationFailure(int StatusCode, string Code, string Message);

    public async Task<(ValidatedImage? Image, ImageValidationFailure? Error)> ValidateAndSanitizeAsync(
        IFormFile? file, CancellationToken ct = default)
    {
        if (file == null || file.Length <= 0)
            return (null, new ImageValidationFailure(StatusCodes.Status400BadRequest, "IMAGE_EMPTY", "Upload a nonempty image file."));

        if (file.Length > MaxImageBytes)
            return (null, new ImageValidationFailure(StatusCodes.Status413PayloadTooLarge, "IMAGE_TOO_LARGE", "Image exceeds the 10 MB upload limit."));

        await using var input = file.OpenReadStream();
        using var memory = new MemoryStream();
        await input.CopyToAsync(memory, ct);
        var raw = memory.ToArray();

        if (raw.LongLength != file.Length)
            return (null, new ImageValidationFailure(StatusCodes.Status400BadRequest, "IMAGE_SIZE_MISMATCH", "Uploaded image size mismatch."));

        if (raw.Length > MaxImageBytes)
            return (null, new ImageValidationFailure(StatusCodes.Status413PayloadTooLarge, "IMAGE_TOO_LARGE", "Image exceeds the 10 MB upload limit."));

        if (IsHeicOrHeif(raw))
            return (null, new ImageValidationFailure(StatusCodes.Status415UnsupportedMediaType, "UNSUPPORTED_HEIC", "HEIC/HEIF images are not supported. Convert to JPEG, PNG, or WebP before uploading."));

        var mime = DetectImage(raw);
        if (mime == null)
            return (null, new ImageValidationFailure(StatusCodes.Status415UnsupportedMediaType, "UNSUPPORTED_MEDIA_TYPE", "Only valid JPEG, PNG, or WebP images are accepted."));

        if (!TryReadDimensions(raw, mime, out var width, out var height) || width <= 0 || height <= 0)
            return (null, new ImageValidationFailure(StatusCodes.Status400BadRequest, "IMAGE_CORRUPT", "Image is corrupt or unreadable."));

        if (width > MaxDimensionPx || height > MaxDimensionPx || (long)width * height > MaxPixelCount)
            return (null, new ImageValidationFailure(StatusCodes.Status400BadRequest, "IMAGE_DIMENSIONS_EXCEEDED", "Image dimensions exceed the maximum allowed resolution."));

        var clean = StripMetadata(raw, mime);
        if (clean == null || clean.Length == 0)
            return (null, new ImageValidationFailure(StatusCodes.Status400BadRequest, "IMAGE_CORRUPT", "Image structure could not be verified."));

        var rawName = Path.GetFileName(file.FileName ?? "image");
        if (string.IsNullOrWhiteSpace(rawName)) rawName = "image";
        var safeName = rawName.Length > 255 ? rawName[..255] : rawName;
        var sha256 = Convert.ToHexString(SHA256.HashData(clean));

        return (new ValidatedImage(mime, clean, sha256, width, height, safeName), null);
    }

    public PharmacyUploadedEvidence CreateEntity(
        ValidatedImage image, int pharmacyId, int branchId, int userId,
        string evidenceType, int? draftId, int? prescriptionId, int? billId)
    {
        var evidence = new PharmacyUploadedEvidence
        {
            PharmacyId = pharmacyId,
            BranchId = branchId,
            UploadedByUserId = userId,
            EvidenceType = evidenceType,
            DraftId = draftId,
            PrescriptionId = prescriptionId,
            BillId = billId,
            FileName = image.SafeFileName,
            ContentType = image.ContentType,
            Content = image.CleanBytes,
            Sha256 = image.Sha256,
            UploadedAt = DateTime.UtcNow
        };
        _db.PharmacyUploadedEvidences.Add(evidence);
        return evidence;
    }

    private static bool IsHeicOrHeif(byte[] bytes)
    {
        if (bytes.Length < 12) return false;
        if (!bytes.AsSpan(4, 4).SequenceEqual("ftyp"u8)) return false;
        var brand = System.Text.Encoding.ASCII.GetString(bytes, 8, 4).ToLowerInvariant();
        return brand is "heic" or "heix" or "hevc" or "hevx" or "mif1" or "msf1" or "heim" or "heis";
    }

    private static string? DetectImage(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xff && bytes[1] == 0xd8 && bytes[2] == 0xff) return "image/jpeg";
        if (bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })) return "image/png";
        if (bytes.Length >= 12 && bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }

    private static bool TryReadDimensions(byte[] bytes, string mime, out int width, out int height)
    {
        width = 0;
        height = 0;
        return mime switch
        {
            "image/png" => TryReadPngDimensions(bytes, out width, out height),
            "image/jpeg" => TryReadJpegDimensions(bytes, out width, out height),
            "image/webp" => TryReadWebpDimensions(bytes, out width, out height),
            _ => false
        };
    }

    private static bool TryReadPngDimensions(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 24) return false;
        if (!bytes.AsSpan(12, 4).SequenceEqual("IHDR"u8)) return false;
        width = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(16, 4));
        height = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(20, 4));
        return width > 0 && height > 0;
    }

    private static bool TryReadJpegDimensions(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        int i = 2;
        while (i + 3 < bytes.Length)
        {
            if (bytes[i] != 0xFF) return false;
            while (i < bytes.Length && bytes[i] == 0xFF) i++;
            if (i >= bytes.Length) return false;
            byte marker = bytes[i++];
            if (marker is 0xD8 or 0xD9 or 0x00 || (marker >= 0xD0 && marker <= 0xD7)) continue;
            if (i + 1 >= bytes.Length) return false;
            int len = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i, 2));
            if (len < 2 || i + len > bytes.Length) return false;
            if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
            {
                if (len < 7 || i + 6 >= bytes.Length) return false;
                height = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i + 3, 2));
                width = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i + 5, 2));
                return width > 0 && height > 0;
            }
            if (marker == 0xDA) break; // SOS reached without SOF
            i += len;
        }
        return false;
    }

    private static bool TryReadWebpDimensions(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (bytes.Length < 30) return false;
        var chunk = bytes.AsSpan(12, 4);
        if (chunk.SequenceEqual("VP8 "u8))
        {
            if (bytes.Length < 30) return false;
            width = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26, 2)) & 0x3FFF;
            height = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28, 2)) & 0x3FFF;
            return width > 0 && height > 0;
        }
        if (chunk.SequenceEqual("VP8L"u8))
        {
            if (bytes.Length < 25) return false;
            uint b = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(21, 4));
            width = (int)(b & 0x3FFF) + 1;
            height = (int)((b >> 14) & 0x3FFF) + 1;
            return width > 0 && height > 0;
        }
        if (chunk.SequenceEqual("VP8X"u8))
        {
            if (bytes.Length < 30) return false;
            width = 1 + (bytes[24] | (bytes[25] << 8) | (bytes[26] << 16));
            height = 1 + (bytes[27] | (bytes[28] << 8) | (bytes[29] << 16));
            return width > 0 && height > 0;
        }
        return false;
    }

    private static byte[]? StripMetadata(byte[] bytes, string mime) => mime switch
    {
        "image/jpeg" => StripJpegMetadata(bytes),
        "image/png" => StripPngMetadata(bytes),
        "image/webp" => StripWebpMetadata(bytes),
        _ => null
    };

    private static byte[]? StripJpegMetadata(byte[] bytes)
    {
        using var output = new MemoryStream(bytes.Length);
        output.Write(bytes, 0, 2); // SOI
        int i = 2;
        while (i < bytes.Length)
        {
            if (bytes[i] != 0xFF) return null;
            int markerStart = i;
            while (i < bytes.Length && bytes[i] == 0xFF) i++;
            if (i >= bytes.Length) break;
            byte marker = bytes[i++];
            if (marker == 0xDA) // SOS: copy rest of entropy-coded stream verbatim
            {
                output.Write(bytes, markerStart, bytes.Length - markerStart);
                return output.ToArray();
            }
            if (marker == 0xD9)
            {
                output.WriteByte(0xFF);
                output.WriteByte(0xD9);
                return output.ToArray();
            }
            if (marker == 0x00 || (marker >= 0xD0 && marker <= 0xD7))
            {
                output.Write(bytes, markerStart, i - markerStart);
                continue;
            }
            if (i + 1 >= bytes.Length) return null;
            int len = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(i, 2));
            if (len < 2 || i + len > bytes.Length) return null;

            // Drop APP1..APP15 (EXIF/XMP/IPTC/ICC/Adobe) and COM (0xFE); keep APP0 (JFIF) & all structural segments
            bool drop = (marker >= 0xE1 && marker <= 0xEF) || marker == 0xFE;
            if (!drop)
            {
                output.Write(bytes, markerStart, (i - markerStart) + len);
            }
            i += len;
        }
        return output.ToArray();
    }

    private static byte[]? StripPngMetadata(byte[] bytes)
    {
        if (bytes.Length < 8) return null;
        using var output = new MemoryStream(bytes.Length);
        output.Write(bytes, 0, 8);
        int i = 8;
        bool sawIhdr = false, sawIdat = false, sawIend = false;
        while (i + 12 <= bytes.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(i, 4));
            if (len > int.MaxValue - 12 || i + 12 + (int)len > bytes.Length) return null;
            var type = System.Text.Encoding.ASCII.GetString(bytes, i + 4, 4);
            if (type == "IHDR") sawIhdr = true;
            if (type == "IDAT") sawIdat = true;
            bool drop = type is "eXIf" or "tEXt" or "iTXt" or "zTXt" or "tIME";
            if (!drop)
            {
                output.Write(bytes, i, 12 + (int)len);
            }
            i += 12 + (int)len;
            if (type == "IEND")
            {
                sawIend = true;
                break;
            }
        }
        return sawIhdr && sawIdat && sawIend ? output.ToArray() : null;
    }

    private static byte[]? StripWebpMetadata(byte[] bytes)
    {
        if (bytes.Length < 12) return null;
        using var body = new MemoryStream(bytes.Length);
        int i = 12;
        bool hasImageChunk = false;
        while (i + 8 <= bytes.Length)
        {
            var fourCc = System.Text.Encoding.ASCII.GetString(bytes, i, 4);
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(i + 4, 4));
            int paddedSize = (int)chunkSize + ((chunkSize & 1) == 1 ? 1 : 0);
            if (chunkSize > int.MaxValue - 8 || i + 8 + paddedSize > bytes.Length) return null;

            if (fourCc is "VP8 " or "VP8L" or "VP8X" or "ALPH" or "ANIM" or "ANMF")
                hasImageChunk = true;

            bool drop = fourCc is "EXIF" or "XMP ";
            if (!drop)
            {
                body.Write(bytes, i, 8 + paddedSize);
            }
            i += 8 + paddedSize;
        }
        if (!hasImageChunk) return null;
        var payload = body.ToArray();
        var result = new byte[12 + payload.Length];
        "RIFF"u8.CopyTo(result.AsSpan(0, 4));
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4, 4), (uint)(4 + payload.Length));
        "WEBP"u8.CopyTo(result.AsSpan(8, 4));
        payload.CopyTo(result, 12);
        return result;
    }
}
