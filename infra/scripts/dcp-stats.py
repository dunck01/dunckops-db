#!/usr/bin/env python3
"""
DCP Stats — Analyze Kimi CLI session context to estimate token usage and savings.
Reads context.jsonl files from ~/.kimi/sessions/ and computes rough statistics.

Usage:
    python infra/scripts/dcp-stats.py
    python infra/scripts/dcp-stats.py --session <session_id>
"""

import argparse
import glob
import json
import os
import sys
from pathlib import Path


def estimate_tokens(text: str) -> int:
    """Very rough token estimator: ~4 chars per token for English/code."""
    if not text:
        return 0
    return max(1, len(text) // 4)


def analyze_context_file(path: Path):
    """Analyze a single context.jsonl file."""
    total_input_tokens = 0
    total_output_tokens = 0
    compaction_events = 0
    tool_calls = 0
    user_messages = 0
    assistant_messages = 0
    error_messages = 0

    with open(path, "r", encoding="utf-8") as f:
        for line in f:
            line = line.strip()
            if not line:
                continue
            try:
                msg = json.loads(line)
            except json.JSONDecodeError:
                continue

            role = msg.get("role", "")
            content = msg.get("content", "")

            # Handle nested content (list of blocks)
            if isinstance(content, list):
                text_parts = []
                for block in content:
                    if isinstance(block, dict):
                        if block.get("type") == "text":
                            text_parts.append(block.get("text", ""))
                        elif block.get("type") == "think":
                            text_parts.append(block.get("think", ""))
                content = "\n".join(text_parts)
            elif not isinstance(content, str):
                content = json.dumps(content)

            # Count tokens
            tokens = estimate_tokens(content)

            if role == "user":
                total_input_tokens += tokens
                user_messages += 1
            elif role == "assistant":
                total_output_tokens += tokens
                assistant_messages += 1
                # Check for errors in tool results
                if "error" in content.lower() or "failed" in content.lower():
                    error_messages += 1
            elif role == "tool":
                total_output_tokens += tokens
                tool_calls += 1
            elif role == "_system_prompt":
                total_input_tokens += tokens
            elif role == "_checkpoint":
                compaction_events += 1

    total_tokens = total_input_tokens + total_output_tokens

    # Estimate caveman savings (heuristic: ~65% output reduction)
    estimated_normal_output = int(total_output_tokens / 0.35)
    estimated_savings = estimated_normal_output - total_output_tokens

    return {
        "file": str(path),
        "user_messages": user_messages,
        "assistant_messages": assistant_messages,
        "tool_calls": tool_calls,
        "error_messages": error_messages,
        "compaction_events": compaction_events,
        "input_tokens": total_input_tokens,
        "output_tokens": total_output_tokens,
        "total_tokens": total_tokens,
        "estimated_normal_output": estimated_normal_output,
        "estimated_savings": estimated_savings,
    }


def find_session_contexts(session_id: str = None):
    """Find all context.jsonl files in Kimi sessions."""
    home = Path.home()
    sessions_dir = home / ".kimi" / "sessions"

    if session_id:
        pattern = str(sessions_dir / session_id / "*" / "context.jsonl")
    else:
        pattern = str(sessions_dir / "*" / "*" / "context.jsonl")

    return sorted(glob.glob(pattern), key=os.path.getmtime, reverse=True)


def main():
    parser = argparse.ArgumentParser(description="DCP Stats for Kimi CLI sessions")
    parser.add_argument("--session", help="Specific session ID to analyze")
    parser.add_argument("--top", type=int, default=5, help="Number of recent sessions to show")
    args = parser.parse_args()

    files = find_session_contexts(args.session)
    if not files:
        print("No context.jsonl files found.")
        sys.exit(1)

    print(f"Found {len(files)} context file(s).{' Showing top ' + str(args.top) + '.' if not args.session else ''}\n")

    for filepath in files[: args.top]:
        stats = analyze_context_file(Path(filepath))
        print(f"Session: {stats['file']}")
        print(f"  Messages: {stats['user_messages']} user, {stats['assistant_messages']} assistant, {stats['tool_calls']} tool")
        print(f"  Compactions: {stats['compaction_events']}")
        print(f"  Errors seen: {stats['error_messages']}")
        print(f"  Tokens — Input: {stats['input_tokens']:,}, Output: {stats['output_tokens']:,}, Total: {stats['total_tokens']:,}")
        print(f"  Estimated caveman savings: ~{stats['estimated_savings']:,} tokens ({stats['estimated_savings'] / max(1, stats['estimated_normal_output']) * 100:.0f}%)")
        print()


if __name__ == "__main__":
    main()
