using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DocVersion.Server.Services;

public class FilePathException : Exception
{
    public int StatusCode { get; }

    private FilePathException(string message, int statusCode) : base(message)
    {
        StatusCode = statusCode;
    }

    public static FilePathException Invalid() =>
        new("The path is not valid.", StatusCodes.Status400BadRequest);

    public static FilePathException NameTaken() =>
        new("A file or folder with that name already exists.", StatusCodes.Status409Conflict);

    public static FilePathException TooLong() =>
        new("The name or path is too long.", StatusCodes.Status414UriTooLong);

    public static FilePathException ForbiddenName(string name) =>
        new($"\"{name}\" does not work on Windows. Avoid < > : \" | ? * and a dot or space at the end.",
            StatusCodes.Status422UnprocessableEntity);

    public static FilePathException StorageFull(long maxMegabytes) =>
        new($"Your storage is full ({maxMegabytes} MB). Delete files and empty the recycle bin to free space.",
            StatusCodes.Status507InsufficientStorage);

    public static FilePathException AppStorageFull() =>
        new("The app's storage is full, so nothing new can be saved right now. Your saved files still work.",
            StatusCodes.Status507InsufficientStorage);
}

public class FilePathExceptionFilter : ExceptionFilterAttribute
{
    public override void OnException(ExceptionContext context)
    {
        if (context.Exception is FilePathException ex)
            context.Result = new ObjectResult(new { ex.Message }) { StatusCode = ex.StatusCode };
    }
}
