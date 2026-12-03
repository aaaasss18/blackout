// SPDX-License-Identifier: GPL-2.0-or-later
// Qualified NVIDIA/MSI PCI pairs registered on internal bus 1, address 0x68 by MSIGPUv2ControllerDetect.
using System.Collections.Generic;

internal static class MsiModels
{
    private static readonly Dictionary<uint,string> Cards=new Dictionary<uint,string>
    {
        { 0x28825160, "MSI GeForce RTX 4060 Gaming X" },
        { 0x28825164, "MSI GeForce RTX 4060 Gaming X NV Edition" },
        { 0x28035152, "MSI GeForce RTX 4060 Ti Gaming X" },
        { 0x28055172, "MSI GeForce RTX 4060 Ti 16GB Gaming X" },
        { 0x28055171, "MSI GeForce RTX 4060 Ti 16GB Gaming X Slim White" },
        { 0x27865136, "MSI GeForce RTX 4070 Gaming X Trio" },
        { 0x2786513F, "MSI GeForce RTX 4070 Gaming X Slim" },
        { 0x2786E131, "MSI GeForce RTX 4070 Gaming X Slim White" },
        { 0x2783513F, "MSI GeForce RTX 4070 SUPER Gaming X Slim" },
        { 0x2783E131, "MSI GeForce RTX 4070 SUPER Gaming X Slim White" },
        { 0x2783E134, "MSI GeForce RTX 4070 SUPER Gaming X Slim MLG" },
        { 0x27825132, "MSI GeForce RTX 4070 Ti Gaming X Trio" },
        { 0x27825139, "MSI GeForce RTX 4070 Ti Gaming X Trio White" },
        { 0x2782E132, "MSI GeForce RTX 4070 Ti Gaming X Slim White" },
        { 0x27825133, "MSI GeForce RTX 4070 Ti Suprim X Trio" },
        { 0x27055139, "MSI GeForce RTX 4070 Ti SUPER Gaming X Trio White" },
        { 0x2705E130, "MSI GeForce RTX 4070 Ti SUPER Gaming Slim" },
        { 0x2705E13D, "MSI GeForce RTX 4070 Ti SUPER Gaming X Slim" },
        { 0x2705E13E, "MSI GeForce RTX 4070 Ti SUPER Gaming White X Slim" },
        { 0x2705E132, "MSI GeForce RTX 4070 Ti SUPER Gaming White X Slim" },
        { 0x2704511A, "MSI GeForce RTX 4080 Gaming X Slim White" },
        { 0x27045111, "MSI GeForce RTX 4080 Gaming X Trio" },
        { 0x27045115, "MSI GeForce RTX 4080 Gaming X Trio White" },
        { 0x27045110, "MSI GeForce RTX 4080 Suprim X" },
        { 0x27025117, "MSI GeForce RTX 4080 SUPER Gaming X Slim" },
        { 0x2702511A, "MSI GeForce RTX 4080 SUPER Gaming X Slim White" },
        { 0x27025110, "MSI GeForce RTX 4080 SUPER Suprim X" },
        { 0x27025111, "MSI GeForce RTX 4080 SUPER Gaming X Trio" },
        { 0x26845103, "MSI GeForce RTX 4090 Gaming X Trio" },
        { 0x2684510B, "MSI GeForce RTX 4090 Gaming X Slim" },
        { 0x26845104, "MSI GeForce RTX 4090 Suprim Liquid X" },
        { 0x26845102, "MSI GeForce RTX 4090 Suprim X" },
        { 0x26845105, "MSI GeForce RTX 4090 Suprim X Classic" },
    };
    internal static string Name(uint device,uint subsystem)
    {
        if((device&0xFFFF)!=0x10DE || (subsystem&0xFFFF)!=0x1462) return null;
        string name;
        return Cards.TryGetValue((device&0xFFFF0000)|(subsystem>>16),out name)?name:null;
    }
}
