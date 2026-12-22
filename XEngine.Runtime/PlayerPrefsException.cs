// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;

namespace XEngine.Runtime;

/// <summary>
/// Exception thrown by <see cref="PlayerPrefs"/> when writing preferences to persistent storage fails
/// (for example due to permission errors, I/O errors, or storage quota exhaustion).
/// </summary>
public class PlayerPrefsException : Exception
{
    public PlayerPrefsException(string error) : base(error)
    {
    }

    public PlayerPrefsException(string error, Exception innerException) : base(error, innerException)
    {
    }
}
