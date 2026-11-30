#!/bin/sh
# Stands in for `claude`: always reports a structured diagnosis.
printf '%s' '{"type":"result","subtype":"success","is_error":false,"structured_output":{"outcome":"pass","summary":"diagnosed","reason":"flaky_environment"}}'
