// The program that the package starts. It opens folio.br, which is folio.dll in a compressed form (made by build/pack.cs).
using System.IO.Compression;
using System.Runtime.Loader;

using var folio = new MemoryStream();
using (var packed = new BrotliStream(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "folio.br")), CompressionMode.Decompress)) packed.CopyTo(folio);
folio.Position = 0;
return AssemblyLoadContext.Default.LoadFromStream(folio).EntryPoint!.CreateDelegate<Func<string[], int>>()(args);
