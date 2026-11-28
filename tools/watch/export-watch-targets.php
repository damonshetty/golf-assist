<?php
/**
 * Change-watcher targets for DirectoryKit.Watch. Read-only.
 *
 *   wp eval-file tools/watch/export-watch-targets.php <out.json>
 *
 * Per published official listing: its price page (prices_url) as topic "fees", and its visitor page (source_url) as
 * topic "visitors" when that is a different page. Only http(s) URLs on the club's own site. No emails, phones or notes.
 */
defined( 'ABSPATH' ) || exit( 1 );
$out = (string) ( $args[0] ?? '' );
if ( '' === $out ) {
	WP_CLI::error( 'Usage: wp eval-file export-watch-targets.php <out.json>' );
}
global $wpdb;
$t    = $wpdb->prefix . 'geodir_gd_place_detail';
$rows = $wpdb->get_results( "SELECT post_id, post_title, source_type, prices_url, source_url, prices_checked, last_checked FROM {$t} WHERE post_status = 'publish' ORDER BY post_id", ARRAY_A ); // phpcs:ignore
$iso  = function ( $s ) { return preg_match( '/^(\d{4}-\d\d-\d\d)/', trim( (string) $s ), $m ) ? $m[1] : null; };
$list = array();
foreach ( $rows as $r ) {
	if ( 'official_site' !== $r['source_type'] ) {
		continue;
	}
	$name = html_entity_decode( $r['post_title'], ENT_QUOTES );
	$fees = trim( (string) $r['prices_url'] );
	$vis  = trim( (string) $r['source_url'] );
	if ( preg_match( '#^https?://#', $fees ) ) {
		$list[] = array( 'id' => (string) $r['post_id'], 'name' => $name, 'topic' => 'fees', 'url' => $fees, 'listing_checked_on' => $iso( $r['prices_checked'] ) ?? $iso( $r['last_checked'] ) );
	}
	if ( preg_match( '#^https?://#', $vis ) && rtrim( $vis, '/' ) !== rtrim( $fees, '/' ) ) {
		$list[] = array( 'id' => (string) $r['post_id'], 'name' => $name, 'topic' => 'visitors', 'url' => $vis, 'listing_checked_on' => $iso( $r['last_checked'] ) );
	}
}
file_put_contents( $out, wp_json_encode( array( 'meta' => array( 'generated' => gmdate( 'Y-m-d' ), 'count' => count( $list ) ), 'targets' => $list ), JSON_PRETTY_PRINT | JSON_UNESCAPED_SLASHES | JSON_UNESCAPED_UNICODE ) . "\n" );
WP_CLI::success( count( $list ) . " targets -> {$out}" );
