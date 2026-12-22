using SptAuth.Host;
using SptAuth.Linux;

Text.Apply("en");
try
{
    return await Tool.Run(args);
}
catch (UserError ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
