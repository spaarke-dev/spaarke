# Secret-scanning fixtures

`.gitleaks.toml` does not scan this folder. It is the one place for made-up credential patterns that test secret
scanning. Never put a real credential, or a test value another test needs, here.

Controls: `scripts/quality/tests/test_secret_scan.py`.
