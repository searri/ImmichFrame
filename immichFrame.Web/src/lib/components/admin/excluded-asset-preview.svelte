<script lang="ts">
	import { onDestroy } from 'svelte';
	import { Card, CardBody, CardHeader, CardTitle, Field, Select } from '@immich/ui';
	import type { ServerAccountSettings } from '$lib/immichFrameApi';
	import * as adminApi from '$lib/services/admin';

	interface Props {
		account: ServerAccountSettings;
	}

	let { account }: Props = $props();

	const guidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
	const validAssetIds = $derived(
		(account.excludedAssets ?? []).filter((assetId) => guidPattern.test(assetId))
	);

	let selectedId = $state('');
	let loading = $state(false);
	let error = $state<string | null>(null);
	let imageUrl = $state<string | null>(null);
	let requestGeneration = 0;

	function revokeImageUrl() {
		if (imageUrl) {
			URL.revokeObjectURL(imageUrl);
			imageUrl = null;
		}
	}

	function updateSelection() {
		if (validAssetIds.length === 0) {
			selectedId = '';
		} else if (!validAssetIds.includes(selectedId)) {
			selectedId = validAssetIds[0];
		}
	}

	async function loadPreview(assetId: string) {
		const generation = ++requestGeneration;
		revokeImageUrl();
		error = null;
		if (!assetId) {
			loading = false;
			return;
		}

		loading = true;
		try {
			const response = await adminApi.previewAccountAsset(
				$state.snapshot(account) as ServerAccountSettings,
				assetId
			);
			if (generation !== requestGeneration) return;

			if (response.status === 200) {
				imageUrl = URL.createObjectURL(response.data);
			} else {
				const detail = response.data?.detail;
				error = detail || 'Could not load image preview.';
			}
		} catch {
			if (generation === requestGeneration) {
				error = 'Could not load image preview.';
			}
		} finally {
			if (generation === requestGeneration) {
				loading = false;
			}
		}
	}

	$effect(() => {
		validAssetIds;
		selectedId;
		updateSelection();
	});

	$effect(() => {
		void loadPreview(selectedId);
	});

	onDestroy(() => {
		requestGeneration++;
		revokeImageUrl();
	});
</script>

<Card class="h-full">
	<CardHeader>
		<CardTitle>Blocked image preview</CardTitle>
	</CardHeader>
	<CardBody>
		{#if validAssetIds.length === 0}
			<p class="text-sm text-gray-500 dark:text-gray-400">
				Add a valid asset ID to the blocklist to preview it.
			</p>
		{:else}
			<Field label="Asset ID">
				<Select options={validAssetIds} bind:value={selectedId} />
			</Field>
			<p class="mt-3 break-all text-xs text-gray-500 dark:text-gray-400">
				Selected asset: {selectedId}
			</p>

			<div class="mt-4 flex min-h-40 items-center justify-center rounded border border-gray-200 p-3 dark:border-gray-700">
				{#if loading}
					<p class="text-sm text-gray-500 dark:text-gray-400">Loading preview…</p>
				{:else if error}
					<p class="text-sm text-red-600 dark:text-red-400">{error}</p>
				{:else if imageUrl}
					<img
						src={imageUrl}
						alt={`Preview of blocked asset ${selectedId}`}
						class="max-h-96 max-w-full object-contain"
					/>
				{:else}
					<p class="text-sm text-gray-500 dark:text-gray-400">Select an asset to preview it.</p>
				{/if}
			</div>
		{/if}
	</CardBody>
</Card>
