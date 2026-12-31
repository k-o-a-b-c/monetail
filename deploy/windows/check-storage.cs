#:property PublishAot=false

using System;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

if (args.Length != 2 || args[1] is not ("packaged" or "development"))
    throw new ArgumentException("check-storage <Monetail.WinUI.dll> packaged|development");

using var stream = File.OpenRead(args[0]);
using var pe = new PEReader(stream);
var metadata = pe.GetMetadataReader();
var expected = args[1] == "packaged"
    ? ("Windows.Storage", "ApplicationData", "get_LocalFolder")
    : ("System", "Environment", "GetFolderPath");
foreach (var handle in metadata.MemberReferences)
{
    var member = metadata.GetMemberReference(handle);
    if (member.Parent.Kind != HandleKind.TypeReference)
        continue;

    var type = metadata.GetTypeReference((TypeReferenceHandle)member.Parent);
    var reference = (metadata.GetString(type.Namespace), metadata.GetString(type.Name), metadata.GetString(member.Name));
    if (reference == expected)
    {
        Console.WriteLine($"{args[1]}: 保存先のAPI参照を確認しました: {args[0]}");
        return;
    }
}

// 配置物のホストDLLが使うAPIを確認する。OSの保存動作は署名済み実機試験に分ける。
throw new InvalidDataException($"{args[1]}: 保存先のAPI参照がありません: {args[0]}");
