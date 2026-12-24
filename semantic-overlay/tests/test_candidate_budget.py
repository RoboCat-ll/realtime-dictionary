import json
import unittest
from unittest.mock import patch
import server


class CandidateBudgetTests(unittest.TestCase):
    def setUp(self):
        self.names = ['RAG', 'LLM', 'PMF', 'K8s', 'JWT', 'FAISS', '向量数据库', '微服务']
        self.text = '、'.join(self.names)
        self.terms = [{'text': t, 'explanation': '技术概念'} for t in self.names]
        self.content = json.dumps({'explanation': '这些组件参与系统设计。', 'terms': self.terms})

    def test_late_candidates_survive_parse_merge_and_local_pipeline(self):
        self.assertEqual(5, len(server.extract_selection_json(self.content, self.text)['terms']))
        parsed = server.extract_selection_json(self.content, self.text, candidate_limit=10)
        self.assertEqual(self.names, [t['text'] for t in parsed['terms']])
        merged = server.merge_selection_terms(parsed['terms'], [], self.text, 10)
        self.assertEqual(self.names, [t['text'] for t in merged])
        with patch.object(server, 'deterministic_strong_entities', return_value={'entities': [
            {'text': t, 'start': self.text.index(t)} for t in self.names]}):
            self.assertEqual(8, len(server.selection_local_terms(self.text, 10)))
            self.assertEqual(5, len(server.selection_local_terms(self.text)))

    def test_cache_and_budget_are_bounded(self):
        self.assertNotEqual(server.selection_cache_key(self.text, False, 5), server.selection_cache_key(self.text, False, 10))
        for value in (None, True, 999999, -1, 'all', 10.5):
            self.assertEqual(5, server.selection_candidate_limit(value))
        many = [{'text': 'Concept%d' % i, 'explanation': ''} for i in range(20)]
        self.assertEqual(10, len(server.prune_selection_terms(' '.join(t['text'] for t in many), many, 10)))

    def test_expansion_keeps_one_request_and_existing_token_deadline(self):
        with patch.object(server, 'selected_text_key', return_value='isolated-test'), \
             patch.object(server, 'get_cached_analysis', return_value=None), \
             patch.object(server, 'cache_analysis'), \
             patch.object(server, 'call_llm_with_deadline', return_value=self.content) as call:
            result = server.analyze_selection(self.text, candidate_limit=10)
        self.assertEqual('model', result['analysis_mode'])
        self.assertGreater(len(result['terms']), 5)
        self.assertEqual(1, call.call_count)
        self.assertEqual(500, call.call_args.kwargs['max_tokens'])
        self.assertEqual(server.ANALYSIS_TIMEOUT_SECONDS, call.call_args.kwargs['deadline_seconds'])
        self.assertIn('最多 10 个', call.call_args.args[0][0]['content'])
