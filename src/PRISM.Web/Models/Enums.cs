namespace PRISM.Web.Models;

public enum ProcessingStatus
{
    Pending = 0,
    Processed = 1,
    TextUnavailable = 2,
    Failed = 3
}

public enum AnswerMode
{
    RetrievalOnly = 0,
    AiGenerated = 1
}
