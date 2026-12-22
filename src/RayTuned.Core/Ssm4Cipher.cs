namespace RayTuned.Core;

/// <summary>Encrypts one flash block before it goes out to the bootloader, which decrypts it on the way in.</summary>
public interface IFlashBlockCipher
{
    byte[] Encrypt(byte[] block);
}

/// <summary>No encryption: sends flash bytes as-is. Only the simulator's fake bootloader accepts this — a real Subaru bootloader never does.</summary>
public sealed class NoFlashEncryption : IFlashBlockCipher
{
    public byte[] Encrypt(byte[] block) => block;
}

/// <summary>
/// The cipher the Hitachi turbo ECUs (SH7059, SH72543R, SH72544R) want on every block that's written to them. It only encrypts:
/// reads come back plain, so RayTuned has nothing to decrypt.
///
/// Credit: Jengacat / FastECU (GPL-3.0). This is encrypt_payload and calculate_payload from
/// flash_ecu_subaru_hitachi_sh72543r_can.cpp, with FastECU's key words, changed to C# for RayTuned in December 2026.
/// Checked against a real capture: erased flash (FF FF FF FF) goes out as 94 14 78 D7.
/// </summary>
public sealed class Ssm4Cipher : IFlashBlockCipher
{
    private static readonly ushort[] EncryptIndex = { 0xB740, 0x42DA, 0xA7CA, 0x5FB1 };

    public byte[] Encrypt(byte[] block)
    {
        if (block.Length % 4 != 0) throw new ArgumentException($"The cipher works on 4 bytes at a time; block size was {block.Length}");
        return DensoSh72531.Crypt(block, EncryptIndex);
    }
}
