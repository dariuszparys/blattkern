if (args is not [var fontPath, var outputPath])
    throw new ArgumentException("Supply the fixture TrueType font and the output PDF path.");

File.WriteAllBytes(outputPath, HandoffInvoice.CreatePages(File.ReadAllBytes(fontPath)));
