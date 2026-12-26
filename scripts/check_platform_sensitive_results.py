"""Reject a green .NET run without the required platform-sensitive reconnect tests."""

import argparse
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

from check_postgres_results import verify


REQUIRED_TESTS = {
    ("SystemStatusAndSpRouteTests", "EndToEndStartupOfflineAutoRecoverPollingTimeoutHoldAndRebuildViaHttpEndpoint"),
    ("DualStreamGrpcIntegrationTests", "RebuildInstrumentSessionViaControlStreamRebuildsTcpAndPreservesOperatorConfirmationGate"),
    ("CliTests", "Cli_ExecutesAllWindows_AgainstLambda35PeakRealHardwareProfile_AndPasses"),
}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("results", type=Path)
    args = parser.parse_args()
    try:
        verify(args.results, REQUIRED_TESTS)
    except (OSError, ValueError, ET.ParseError) as error:
        sys.exit(f"Platform-sensitive reconnect checks: {error}")
    print(f"Platform-sensitive reconnect checks: {len(REQUIRED_TESTS)} required tests passed.")
