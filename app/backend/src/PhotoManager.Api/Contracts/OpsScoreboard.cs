namespace PhotoManager.Api.Contracts;

/// <summary>How well the agent finds injected faults: reviews that ran during a drill, and how many named its symptom.</summary>
/// <param name="Reviews">Reviews with a report that ran during a drill.</param>
/// <param name="DetectedByGemini">How many of them Gemini's findings named the drill's symptom in.</param>
/// <param name="SecondOpinions">Completed second opinions on such reviews.</param>
/// <param name="DetectedByClaude">How many of them named the symptom (Claude's findings, or Gemini's it agreed with).</param>
/// <param name="QuietReviews">Reviews with a report that ran with no drill.</param>
/// <param name="QuietWarnings">How many of those reported a warning or worse (real problems, or false alarms).</param>
public sealed record OpsScoreboard(int Reviews, int DetectedByGemini, int SecondOpinions, int DetectedByClaude, int QuietReviews, int QuietWarnings);
