# CodeBac AI Service Contract (`codebac-ai`, §15.7)

This document defines the frozen HTTP/JSON contract between the CodeBac Main Backend and the external `codebac-ai` microservice.

> **Scope note:** `codebac-ai` provides the **RAG Tutor** (`POST /tutor/ask`, `GET /lessons`) and internal AI proxy endpoints. Personalization, weak-topic analytics, and learning recommendations are computed strictly inside the Main Backend (`WeakTopicService` / Phase D `D1`) — there is no AI recommendations endpoint or dependency.

---

## Protocol Rules

- **Authentication header:** `X-Internal-Key: <AiService:InternalKey>` sent on outbound calls when configured (never logged).
- **Correlation header:** `X-Correlation-Id: <correlation-id>` forwarded on every request.
- **Timeout:** bounded by `AiService:TimeoutSeconds` (default `10` seconds).
- **No PII:** Never include user emails, full names, phone numbers, or account identifiers in AI requests.
- **Output validation:** The Main Backend validates IDs, caps string/array lengths, and rejects malformed records before persisting or returning AI output.
- **Error envelope:** Non-2xx responses use RFC 7807 Problem Details; backend callers map unreachable/timed-out configured calls to `503 AI_UNAVAILABLE` (or `503 AI_FEEDBACK_UNAVAILABLE` for background review retries) and degrade gracefully when `AiService:BaseUrl` is unset.

---

## Endpoints & JSON Examples

### 1. `POST /tutor/ask` (RAG Tutor)

**Request**
```json
{
  "message": "How does a while loop stop in Python?",
  "history": [
    { "role": "user", "content": "What is a loop?" },
    { "role": "assistant", "content": "A loop repeats a block of code while a condition holds." }
  ],
  "weakTopics": ["Loops & Iteration"],
  "lessonId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "language": "python"
}
```

**Response (`200 OK`)**
```json
{
  "answer": "A while loop checks its condition before every iteration and stops once the condition becomes False.",
  "sources": [
    {
      "sourceType": "lesson",
      "sourceId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "title": "Lesson 4: While Loops"
    },
    {
      "sourceType": "summary",
      "sourceId": "7b21c440-41e0-4450-861e-98119b1e2002",
      "title": "Loop Termination Pitfalls"
    }
  ],
  "outOfScope": false
}
```

---

### 2. `GET /lessons` (Indexed RAG Lessons)

**Response (`200 OK`)**
```json
{
  "lessons": [
    {
      "lessonId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
      "title": "While Loops",
      "unitTitle": "Control Flow"
    }
  ]
}
```

---

### 3. `POST /internal/code-review`

**Request**
```json
{
  "exerciseStatement": "Read two integers and print their sum.",
  "language": "python",
  "sourceCode": "a = int(input())\nb = int(input())\nprint(a + b)",
  "testResults": [
    {
      "input": "3\n5\n",
      "executionStatus": "Success",
      "passed": true,
      "isHidden": false
    }
  ]
}
```

**Response (`200 OK`)**
```json
{
  "feedback": "Clean solution! You parsed both inputs directly and printed the sum without unnecessary variables."
}
```

---

### 4. `POST /internal/hint`

**Request**
```json
{
  "exerciseStatement": "Read two integers and print their sum.",
  "sourceCode": "a = input()",
  "hintNumber": 1,
  "language": "python"
}
```

**Response (`200 OK`)**
```json
{
  "hint": "Remember that input() returns a string — convert each line with int() before adding."
}
```

---

### 5. `POST /internal/generate-questions`

**Request**
```json
{
  "lessonId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "count": 2,
  "difficulty": "Medium"
}
```

**Response (`200 OK`)**
```json
{
  "questions": [
    {
      "questionText": "What is the output of print(type(5))?",
      "difficulty": "Medium",
      "options": ["<class 'str'>", "<class 'int'>", "<class 'float'>"],
      "correctIndex": 1,
      "explanation": "5 is an integer literal in Python."
    }
  ]
}
```

---

### 6. `POST /internal/index`

**Request**
```json
{
  "sourceType": "lesson",
  "sourceId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
  "text": "Python variables bind names to objects dynamically.",
  "metadata": {
    "unit": "Variables & Types"
  }
}
```

**Response (`200 OK`)**
```json
{
  "chunksIndexed": 3
}
```

---

### 7. `GET /internal/health`

**Response (`200 OK`)**
```json
{
  "ok": true
}
```

