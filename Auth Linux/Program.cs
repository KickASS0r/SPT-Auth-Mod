using SptAuth.Host;
using SptAuth.Linux;

Text.Apply("en");
Plain.Install();
try
{
    return await Tool.Run(args);
}
catch (UserError ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
catch (Exception ex)
{
    // all of them: what the runtime prints itself goes past the filter of the output
    Console.Error.WriteLine(Plain.Line(ex.Message));
    if (ex is not (IOException or UnauthorizedAccessException or InvalidDataException)) Console.Error.WriteLine($"Unexpected error {ex.GetType().Name}\n{ex.StackTrace}");
    return 1;
}
