"""Runs a test of t6 with Modern Warfare 3 players instead: run.py test_proxy"""
import os, runpy, sys
sys.path.insert(1, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "t6"))
runpy.run_module(sys.argv[1], run_name="__main__")
